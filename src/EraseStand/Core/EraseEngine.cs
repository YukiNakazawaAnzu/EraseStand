using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using Microsoft.Win32.SafeHandles;

using EraseStand;

namespace EraseStand.Core;

public enum PatternKind { Random, Zero }
/// <summary>None：上書きだけで読み戻しの照合をしない（0.9.3 から初期値）。</summary>
public enum VerifyMode { Full, Sample10, None }
public enum ErasePhase { Preparing, Writing, Verifying, ReadTest, Finishing }
/// <summary>WrittenUnverified：検証なしで上書きがエラーなく終わった（合格とは呼ばない）。</summary>
public enum EraseResult { Passed, Incomplete, Cancelled, Failed, DryRunCompleted, WrittenUnverified }

public sealed class EraseOptions
{
    public PatternKind Pattern { get; init; } = PatternKind.Random;
    public VerifyMode Verify { get; init; } = VerifyMode.Full;
    /// <summary>SAF-10: 書き込みをせず、照合と読み取りだけ行う。</summary>
    public bool DryRun { get; init; } = true;
    public ulong Seed { get; init; }
    public int ChunkSize { get; init; } = 4 * 1024 * 1024;
}

public sealed class EraseProgress
{
    public ErasePhase Phase { get; init; }
    public long OverallDone { get; init; }
    public long OverallTotal { get; init; }
    public double BytesPerSecond { get; init; }
    public TimeSpan Elapsed { get; init; }
    public TimeSpan? Remaining { get; init; }
    public long WriteErrors { get; init; }
    public long ReadErrors { get; init; }
    public long Mismatches { get; init; }
}

public sealed class EraseOutcome
{
    public EraseResult Result { get; set; }
    public string? FailCode { get; set; }
    public string? Detail { get; set; }
    public long WriteErrorSectors { get; set; }
    public long ReadErrorSectors { get; set; }
    public long MismatchSectors { get; set; }
    public long BytesWritten { get; set; }
    public long BytesVerified { get; set; }
    public TimeSpan Elapsed { get; set; }
    public string LogTextPath { get; set; } = "";
    public string LogJsonPath { get; set; } = "";
    public string LogSha256 { get; set; } = "";
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndedAt { get; set; }
    /// <summary>SMT-07：消去前と消去後の SMART（取れなかったときは Available=false）。</summary>
    public SmartReport? SmartBefore { get; set; }
    public SmartReport? SmartAfter { get; set; }
}

sealed class DeviceLostException(int error) : Exception($"Device lost (Win32 error {error})");
sealed class FatalIoException(string message) : Exception(message);

/// <summary>
/// NIST SP 800-88 の Clear の方法に沿った 1 回上書き＋読み戻し検証。
/// 専用スレッドで Run を呼ぶこと（スリープ抑止がスレッド単位のため）。
/// </summary>
public sealed unsafe class EraseEngine
{
    const int MaxRecordedLbas = 10_000;
    const int MaxLoggedRetries = 1_000;
    const int MaxConsecutiveBadChunks = 16;
    // 取り外し・電源断など：即中止
    static readonly HashSet<int> LostErrors = new() { 2, 6, 21, 55, 433, 1167 };
    // 書き込み禁止・アクセス拒否（マウント中の領域など）・パラメータ不正：即中止
    static readonly HashSet<int> FatalErrors = new() { 1, 5, 19, 87 };
    // 実行中のディスク（正規化したシリアル）。複数台同時実行でも同じディスクは 1 本だけ
    static readonly HashSet<string> Active = new();
    static readonly object ActiveGate = new();
    public const int MaxConcurrent = 4;

    readonly DiskEntry _t;
    readonly EraseOptions _o;
    readonly EraseLog _log;
    readonly Action<EraseProgress> _report;
    readonly CancellationToken _ct;
    readonly EraseOutcome _out = new();
    readonly Stopwatch _sw = new();
    readonly List<SafeFileHandle> _lockedVolumes = new();

    SafeFileHandle? _h;
    byte* _wbuf;
    byte* _rbuf;
    int _sector;
    long _overallDone, _overallTotal, _lastBytes, _lastMs;
    double _ema;
    int _lastPct = -1, _loggedRetries, _recordedLbas;
    ErasePhase _phase = ErasePhase.Preparing;

    public EraseEngine(DiskEntry target, EraseOptions options, EraseLog log, Action<EraseProgress> report, CancellationToken ct)
    {
        _t = target;
        _o = options;
        _log = log;
        _report = report;
        _ct = ct;
    }

    /// <param name="reenumerate">消去直前に一覧を取り直す関数（SAF-04）</param>
    /// <param name="devWriteAllowed">開発用ガード：このシリアルへの書き込みを許すか</param>
    public EraseOutcome Run(Func<List<DiskEntry>> reenumerate, Func<string, bool> devWriteAllowed)
    {
        _sw.Start();
        _out.StartedAt = DateTimeOffset.Now;
        // SAF-09: 同じディスク（シリアル）への同時実行を、画面とは別にエンジン側でも禁止する
        var key = AppSettings.Normalize(_t.Serial);
        bool claimed;
        lock (ActiveGate) claimed = key.Length > 0 && Active.Add(key);
        if (!claimed)
        {
            Fail("already_running", $"Disk with serial {_t.Serial} is already being processed.");
            _out.Elapsed = _sw.Elapsed;
            _out.EndedAt = DateTimeOffset.Now;
            Summarize();
            return _out;
        }
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
        try
        {
            RunCore(reenumerate, devWriteAllowed);
        }
        catch (OperationCanceledException)
        {
            _out.Result = EraseResult.Cancelled;
            _out.Detail = "Cancelled by user.";
            _log.Event("cancelled", new { bytesDone = _overallDone });
        }
        catch (DeviceLostException ex) { Fail("device_lost", ex.Message); }
        catch (FatalIoException ex) { Fail("io_fatal", ex.Message); }
        catch (Exception ex) { Fail("exception", ex.ToString()); }
        finally
        {
            Cleanup();
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            lock (ActiveGate) Active.Remove(key);
        }

        _out.Elapsed = _sw.Elapsed;
        _out.EndedAt = DateTimeOffset.Now;
        Summarize();
        return _out;
    }

    /// <summary>SMART を読み取りコマンドだけで取得してログに残す。失敗しても消去は続ける（USB-02）。</summary>
    SmartReport ReadSmart(string stage)
    {
        SmartReport r;
        try { r = SmartReader.Read(_t); }
        catch (Exception ex) { r = new SmartReport { Available = false, Error = ex.Message }; }
        _log.Event("smart", new
        {
            stage,
            available = r.Available,
            kind = r.Kind.ToString(),
            method = r.Method,
            error = r.Error,
            model = r.Model,
            firmware = r.Firmware,
            wwn = r.Wwn,
            health = r.Health.ToString(),
            powerOnHours = r.PowerOnHours,
            powerCycles = r.PowerCycles,
            temperatureC = r.TemperatureC,
            reallocated = r.Reallocated,
            pending = r.Pending,
            uncorrectable = r.Uncorrectable,
            crcErrors = r.CrcErrors,
            criticalWarning = r.CriticalWarning,
            availableSpare = r.AvailableSpare,
            spareThreshold = r.SpareThreshold,
            percentageUsed = r.PercentageUsed,
            dataUnitsRead = r.DataUnitsRead,
            dataUnitsWritten = r.DataUnitsWritten,
            mediaErrors = r.MediaErrors,
            unsafeShutdowns = r.UnsafeShutdowns,
            attributes = r.Attributes.Select(a => new { id = a.Id, current = a.Current, worst = a.Worst, threshold = a.Threshold, raw = a.Raw }),
        });
        _log.Text(r.Available
            ? $"SMART ({stage}): {r.Method}, health(reference)={r.Health}, power-on hours={r.PowerOnHours?.ToString() ?? "-"}"
            : $"SMART ({stage}): not available ({r.Error})");
        return r;
    }

    void RunCore(Func<List<DiskEntry>> reenumerate, Func<string, bool> devWriteAllowed)
    {
        _log.Event("start", new
        {
            app = AppInfo.Version,
            machine = Environment.MachineName,
            disk = _t.Number,
            friendlyName = _t.FriendlyName,
            vendor = _t.Vendor,
            product = _t.Product,
            revision = _t.Revision,
            serial = _t.Serial,
            identitySource = _t.IdentitySource.ToString(),
            bridgeName = _t.BridgeName,
            bridgeVendor = _t.BridgeVendor,
            bridgeProduct = _t.BridgeProduct,
            bridgeSerial = _t.BridgeSerial,
            rotationRate = _t.RotationRate,
            size = _t.Size,
            sectorSize = _t.SectorSize,
            bus = Fmt.BusName(_t.BusTypeCode),
            media = _t.IsHdd switch { true => "HDD", false => "SSD/Flash", null => "Unknown" },
            method = "NIST SP 800-88 Rev.2 Clear (single overwrite pass)",
            pattern = _o.Pattern.ToString(),
            verify = _o.Verify.ToString(),
            dryRun = _o.DryRun,
            seed = _o.Seed.ToString("X16"),
            chunkSize = _o.ChunkSize,
        });
        _log.Text($"EraseStand {AppInfo.Version} on {Environment.MachineName}");
        _log.Text($"Target: PhysicalDrive{_t.Number} {_t.FriendlyName} / product={_t.Product} rev={_t.Revision} serial={_t.Serial}");
        if (_t.IdentitySource == IdentitySource.Ata)
            _log.Text($"Identity: ATA IDENTIFY via bridge \"{_t.BridgeName}\" (bridge product={_t.BridgeProduct} serial={_t.BridgeSerial})");
        _log.Text($"Size: {_t.Size} bytes, sector {_t.SectorSize} bytes, bus {Fmt.BusName(_t.BusTypeCode)}");
        _log.Text($"Mode: {(_o.DryRun ? "DRY RUN (no writes, read test only)" : "NIST SP 800-88 Rev.2 Clear, single overwrite pass")}, pattern={_o.Pattern}, verify={_o.Verify}, seed={_o.Seed:X16}");
        Report(force: true);

        // SAF-04: 一覧を取り直し、同じ番号に同じディスクがあるか
        // USB ブリッジが一時的に IDENTIFY に応答しないと、値がブリッジのものに戻って一致しない。
        // 取り直しは照合を緩めない（一致したときだけ進む）ので、間をおいて最大 3 回まで試す。
        DiskEntry? fresh = null;
        const int Attempts = 3;
        for (int attempt = 1; attempt <= Attempts; attempt++)
        {
            fresh = reenumerate().FirstOrDefault(d => d.Number == _t.Number);
            if (fresh is not null && SameIdentity(fresh, _t) && fresh.CanErase) break;
            _log.Event("identity_retry", new
            {
                attempt,
                found = fresh is not null,
                serial = fresh?.Serial,
                product = fresh?.Product,
                identitySource = fresh?.IdentitySource.ToString(),
                bridgeSerial = fresh?.BridgeSerial,
                size = fresh?.Size,
                exclude = fresh?.Exclude.ToString(),
                isProtected = fresh?.Protected,
            });
            _log.Text($"Identity re-check {attempt}/{Attempts} did not match: " +
                      (fresh is null ? "disk not found" : $"serial={fresh.Serial} product={fresh.Product} source={fresh.IdentitySource} bridgeSerial={fresh.BridgeSerial} exclude={fresh.Exclude}"));
            if (attempt < Attempts) { _ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)); _ct.ThrowIfCancellationRequested(); }
        }
        if (fresh is null || !SameIdentity(fresh, _t))
        {
            string reason = fresh is null ? "disk not found at this number"
                : fresh.IdentitySource != _t.IdentitySource && _t.IdentitySource == IdentitySource.Ata
                    ? "the drive did not answer ATA IDENTIFY through the USB bridge"
                    : $"now serial={fresh.Serial} product={fresh.Product} size={fresh.Size}";
            Fail("identity_changed", $"The disk at this number no longer matches the selected disk ({reason}).");
            return;
        }
        if (!fresh.CanErase)
        {
            Fail("not_erasable", $"The disk is now excluded or protected (exclude={fresh.Exclude}, protected={fresh.Protected}).");
            return;
        }
        if (!_o.DryRun && !devWriteAllowed(fresh.Serial))
        {
            Fail("dev_guard", "Serial is not listed in devWriteAllowSerials (settings.json).");
            return;
        }
        _log.Event("identity_rechecked", new { stage = "enumeration" });

        uint access = _o.DryRun ? Native.GENERIC_READ : Native.GENERIC_READ | Native.GENERIC_WRITE;
        uint flags = Native.FILE_FLAG_NO_BUFFERING | (_o.DryRun ? 0u : Native.FILE_FLAG_WRITE_THROUGH);
        _h = Native.OpenDisk(_t.Number, access, flags, out int openErr);
        if (_h.IsInvalid)
        {
            Fail("open_failed", $"Cannot open PhysicalDrive{_t.Number} (Win32 error {openErr}).");
            return;
        }
        if (!HandleMatches(out string why))
        {
            Fail("identity_mismatch", why);
            return;
        }
        _log.Event("identity_rechecked", new { stage = "handle" });

        _out.SmartBefore = ReadSmart("before");
        _ct.ThrowIfCancellationRequested();

        _sector = _t.SectorSize;
        if (_sector <= 0 || _o.ChunkSize % _sector != 0 || _o.ChunkSize % 4096 != 0 || _t.Size % _sector != 0)
        {
            Fail("geometry", $"Unsupported geometry: size={_t.Size}, sector={_sector}, chunk={_o.ChunkSize}.");
            return;
        }

        if (!_o.DryRun)
        {
            // SAF-06: ボリュームをすべてロック・マウント解除。1 つでも失敗したら中止
            foreach (var vp in fresh.VolumePaths)
            {
                var vh = Native.LockAndDismount(vp, out int err);
                if (vh is null)
                {
                    Fail("volume_lock_failed", $"Cannot lock/dismount {vp} (Win32 error {err}). Close programs using this disk.");
                    return;
                }
                _lockedVolumes.Add(vh);
                _log.Event("volume_locked", new { path = vp });
                _log.Text($"Locked and dismounted {vp}");
            }
            if (!HandleMatches(out why))
            {
                Fail("identity_mismatch", why);
                return;
            }
        }

        _wbuf = (byte*)NativeMemory.AlignedAlloc((nuint)_o.ChunkSize, 4096);
        _rbuf = (byte*)NativeMemory.AlignedAlloc((nuint)_o.ChunkSize, 4096);
        long chunks = (_t.Size + _o.ChunkSize - 1) / _o.ChunkSize;

        bool readBack = _o.DryRun || _o.Verify != VerifyMode.None;
        long verifyBytes = !readBack ? 0 : _o.DryRun || _o.Verify == VerifyMode.Full ? _t.Size : SampledBytes(chunks);
        _overallTotal = (_o.DryRun ? 0 : _t.Size) + verifyBytes;

        if (!_o.DryRun)
        {
            WritePass(chunks);
            if (!Native.FlushFileBuffers(_h))
                _log.Event("flush_failed", new { error = Marshal.GetLastWin32Error() });
            _log.Text($"Write pass finished: {_out.BytesWritten} bytes, write error sectors {_out.WriteErrorSectors}");
        }

        if (readBack)
        {
            ReadPass(chunks, compare: !_o.DryRun, sample: !_o.DryRun && _o.Verify == VerifyMode.Sample10);
            _log.Text($"{(_o.DryRun ? "Read test" : "Verify pass")} finished: {_out.BytesVerified} bytes, read error sectors {_out.ReadErrorSectors}, mismatch sectors {_out.MismatchSectors}");
        }
        else _log.Text("Verify pass skipped (verification: none).");

        _phase = ErasePhase.Finishing;
        Report(force: true);
        _out.SmartAfter = ReadSmart("after");

        if (_o.DryRun) _out.Result = EraseResult.DryRunCompleted;
        else if (_out.WriteErrorSectors + _out.ReadErrorSectors + _out.MismatchSectors > 0) _out.Result = EraseResult.Incomplete;
        else if (_o.Verify == VerifyMode.None) _out.Result = EraseResult.WrittenUnverified;
        else _out.Result = EraseResult.Passed;
    }

    void WritePass(long chunks)
    {
        _phase = ErasePhase.Writing;
        _log.Event("phase", new { phase = "write" });
        if (_o.Pattern == PatternKind.Zero) NativeMemory.Clear(_wbuf, (nuint)_o.ChunkSize);
        int badRun = 0;
        for (long i = 0; i < chunks; i++)
        {
            _ct.ThrowIfCancellationRequested();
            long off = i * _o.ChunkSize;
            int len = (int)Math.Min(_o.ChunkSize, _t.Size - off);
            if (_o.Pattern == PatternKind.Random) Pattern.FillRandom(new Span<byte>(_wbuf, len), _o.Seed, i);

            if (TryIo(write: true, off, _wbuf, len, attempts: 3))
            {
                badRun = 0;
            }
            else
            {
                if (++badRun > MaxConsecutiveBadChunks) throw new FatalIoException("Too many consecutive failing chunks while writing.");
                for (int s = 0; s < len / _sector; s++)
                {
                    long so = off + (long)s * _sector;
                    if (!TryIo(write: true, so, _wbuf + (long)s * _sector, _sector, attempts: 2))
                    {
                        _out.WriteErrorSectors++;
                        RecordLba("write_error", so / _sector);
                    }
                }
            }
            _out.BytesWritten += len;
            Advance(len);
        }
    }

    void ReadPass(long chunks, bool compare, bool sample)
    {
        _phase = compare ? ErasePhase.Verifying : ErasePhase.ReadTest;
        _log.Event("phase", new { phase = compare ? "verify" : "read_test", sample });
        if (compare && _o.Pattern == PatternKind.Zero) NativeMemory.Clear(_wbuf, (nuint)_o.ChunkSize);
        long last = chunks - 1;
        int badRun = 0;
        for (long i = 0; i < chunks; i++)
        {
            _ct.ThrowIfCancellationRequested();
            if (sample && !Pattern.IsSampled(_o.Seed, i, last)) continue;
            long off = i * _o.ChunkSize;
            int len = (int)Math.Min(_o.ChunkSize, _t.Size - off);
            if (compare && _o.Pattern == PatternKind.Random) Pattern.FillRandom(new Span<byte>(_wbuf, len), _o.Seed, i);

            if (TryIo(write: false, off, _rbuf, len, attempts: 3))
            {
                badRun = 0;
                if (compare && !Equal(_rbuf, _wbuf, len)) CountMismatches(off, len, skip: null);
            }
            else
            {
                if (++badRun > MaxConsecutiveBadChunks) throw new FatalIoException("Too many consecutive failing chunks while reading.");
                int n = len / _sector;
                var failed = new bool[n];
                for (int s = 0; s < n; s++)
                {
                    long so = off + (long)s * _sector;
                    if (!TryIo(write: false, so, _rbuf + (long)s * _sector, _sector, attempts: 2))
                    {
                        failed[s] = true;
                        _out.ReadErrorSectors++;
                        RecordLba("read_error", so / _sector);
                    }
                }
                if (compare) CountMismatches(off, len, failed);
            }
            _out.BytesVerified += len;
            Advance(len);
        }
    }

    void CountMismatches(long off, int len, bool[]? skip)
    {
        int n = len / _sector;
        for (int s = 0; s < n; s++)
        {
            if (skip is not null && skip[s]) continue;
            if (!Equal(_rbuf + (long)s * _sector, _wbuf + (long)s * _sector, _sector))
            {
                _out.MismatchSectors++;
                RecordLba("mismatch", (off + (long)s * _sector) / _sector);
            }
        }
    }

    static bool Equal(byte* a, byte* b, int len) => new ReadOnlySpan<byte>(a, len).SequenceEqual(new ReadOnlySpan<byte>(b, len));

    bool TryIo(bool write, long off, byte* p, int len, int attempts)
    {
        for (int a = 1; a <= attempts; a++)
        {
            int err;
            bool ok = write ? Native.WriteAt(_h!, off, p, len, out err) : Native.ReadAt(_h!, off, p, len, out err);
            if (ok) return true;
            if (LostErrors.Contains(err)) throw new DeviceLostException(err);
            if (FatalErrors.Contains(err)) throw new FatalIoException($"{(write ? "Write" : "Read")} failed at offset {off} (Win32 error {err}: {new Win32Exception(err).Message}).");
            if (_loggedRetries++ < MaxLoggedRetries)
                _log.Event("io_retry", new { op = write ? "write" : "read", offset = off, length = len, attempt = a, error = err });
        }
        return false;
    }

    void RecordLba(string type, long lba)
    {
        if (_recordedLbas++ < MaxRecordedLbas) _log.Event(type, new { lba });
    }

    long SampledBytes(long chunks)
    {
        long total = 0, last = chunks - 1;
        for (long i = 0; i < chunks; i++)
            if (Pattern.IsSampled(_o.Seed, i, last))
                total += Math.Min(_o.ChunkSize, _t.Size - i * _o.ChunkSize);
        return total;
    }

    void Advance(long n)
    {
        _overallDone += n;
        Report(force: false);
    }

    void Report(bool force)
    {
        long ms = _sw.ElapsedMilliseconds;
        if (!force && ms - _lastMs < 500) return;
        double dt = (ms - _lastMs) / 1000.0;
        if (dt > 0.05 && _overallDone > _lastBytes)
        {
            double inst = (_overallDone - _lastBytes) / dt;
            _ema = _ema == 0 ? inst : 0.3 * inst + 0.7 * _ema;
        }
        _lastMs = ms;
        _lastBytes = _overallDone;

        TimeSpan? remaining = _ema > 0 && _overallTotal > 0
            ? TimeSpan.FromSeconds((_overallTotal - _overallDone) / _ema)
            : null;

        _report(new EraseProgress
        {
            Phase = _phase,
            OverallDone = _overallDone,
            OverallTotal = _overallTotal,
            BytesPerSecond = _ema,
            Elapsed = _sw.Elapsed,
            Remaining = remaining,
            WriteErrors = _out.WriteErrorSectors,
            ReadErrors = _out.ReadErrorSectors,
            Mismatches = _out.MismatchSectors,
        });

        if (_overallTotal > 0)
        {
            int pct = (int)(_overallDone * 100 / _overallTotal);
            if (pct > _lastPct)
            {
                _lastPct = pct;
                _log.Event("progress", new { percent = pct, phase = _phase.ToString(), bytes = _overallDone, bytesPerSecond = (long)_ema });
                if (pct % 10 == 0) _log.Text(string.Create(CultureInfo.InvariantCulture, $"Progress {pct}% ({_phase}), {_ema / 1e6:F1} MB/s"));
            }
        }
    }

    bool HandleMatches(out string why)
    {
        try
        {
            var desc = Native.QueryDescriptor(_h!);
            long len = Native.GetLength(_h!);
            int num = Native.GetDeviceNumber(_h!);
            if (num != _t.Number) { why = $"Device number changed ({num} != {_t.Number})."; return false; }
            if (desc.Serial != _t.DescriptorSerial) { why = "Serial number does not match the selected disk."; return false; }
            if (desc.Product != _t.DescriptorProduct) { why = "Product ID does not match the selected disk."; return false; }
            if (len != _t.Size) { why = $"Size does not match ({len} != {_t.Size})."; return false; }
            if (_t.IdentitySource == IdentitySource.Ata)
            {
                // USB ブリッジ越しに選んだディスクは、IDENTIFY でもう一度ドライブ本来の型番・シリアル・容量を照合する。
                // ドライランのハンドルは読み取りだけなので、パススルー用に開き直す（同じ PhysicalDrive 番号、上で番号は照合済み）。
                var errors = new List<string>();
                AtaIdentity? id = null;
                for (int attempt = 1; attempt <= 3 && id is null; attempt++)
                {
                    if (attempt > 1) { _ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)); _ct.ThrowIfCancellationRequested(); }
                    id = SmartReader.Identify(_t.Number, sataDirect: false, handle: _o.DryRun ? null : _h, errors);
                }
                if (id is null) { why = $"ATA IDENTIFY failed: {string.Join("; ", errors.Distinct())}"; return false; }
                if (id.Serial != _t.Serial) { why = "Drive serial number (ATA IDENTIFY) does not match the selected disk."; return false; }
                if (id.Model != _t.Product) { why = "Drive model (ATA IDENTIFY) does not match the selected disk."; return false; }
                if (id.Capacity != _t.Size) { why = $"Drive capacity (ATA IDENTIFY) does not match ({id.Capacity} != {_t.Size})."; return false; }
            }
            why = "";
            return true;
        }
        catch (Win32Exception ex)
        {
            why = $"Identity query failed: {ex.Message}";
            return false;
        }
    }

    static bool SameIdentity(DiskEntry a, DiskEntry b) =>
        a.Serial == b.Serial && a.Product == b.Product && a.Size == b.Size && a.BusTypeCode == b.BusTypeCode &&
        a.IdentitySource == b.IdentitySource && a.BridgeSerial == b.BridgeSerial && a.BridgeProduct == b.BridgeProduct;

    void Fail(string code, string detail)
    {
        _out.Result = EraseResult.Failed;
        _out.FailCode = code;
        _out.Detail = detail;
        _log.Event("failed", new { code, detail });
        _log.Text($"FAILED [{code}] {detail}");
    }

    void Cleanup()
    {
        if (_wbuf != null) { NativeMemory.AlignedFree(_wbuf); _wbuf = null; }
        if (_rbuf != null) { NativeMemory.AlignedFree(_rbuf); _rbuf = null; }
        foreach (var v in _lockedVolumes)
        {
            try { v.Dispose(); } catch { }
        }
        _lockedVolumes.Clear();
        if (_h is { IsInvalid: false } h)
        {
            if (!_o.DryRun) { try { Native.UpdateDiskProperties(h); } catch { } }
            h.Dispose();
        }
    }

    void Summarize()
    {
        _log.Event("result", new
        {
            result = _out.Result.ToString(),
            failCode = _out.FailCode,
            detail = _out.Detail,
            bytesWritten = _out.BytesWritten,
            bytesVerified = _out.BytesVerified,
            writeErrorSectors = _out.WriteErrorSectors,
            readErrorSectors = _out.ReadErrorSectors,
            mismatchSectors = _out.MismatchSectors,
            elapsedSeconds = (long)_out.Elapsed.TotalSeconds,
        });
        _log.Text($"RESULT: {_out.Result}{(_out.FailCode is null ? "" : $" [{_out.FailCode}]")}");
        _log.Text($"Bytes written {_out.BytesWritten}, bytes verified {_out.BytesVerified}, elapsed {(long)_out.Elapsed.TotalSeconds} s");
        _log.Text($"Write error sectors {_out.WriteErrorSectors}, read error sectors {_out.ReadErrorSectors}, mismatch sectors {_out.MismatchSectors}");
        if (!_o.DryRun && _o.Verify == VerifyMode.Sample10) _log.Text("Note: verification was sampled (about 10% of chunks, first and last included).");
        if (!_o.DryRun && _o.Verify == VerifyMode.None) _log.Text("Note: no read-back verification was performed (verification: none). The result is not a verified pass.");
        _log.Text("Note: verification reads back through the drive; data served from the drive's own cache cannot be excluded.");
        _out.LogTextPath = _log.TextPath;
        _out.LogJsonPath = _log.JsonPath;
        _out.LogSha256 = _log.Finish();
    }
}
