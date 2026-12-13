using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace EraseStand.Core;

/// <summary>
/// LOG-01/02: 1 台 1 回の消去ごとにテキストと JSON Lines の 2 ファイル。
/// I18N-04: ログは表示言語によらず英語＋ISO 8601。1 行ごとに書き出すので、途中で落ちても残る。
/// </summary>
public sealed class EraseLog : IDisposable
{
    readonly StreamWriter _text;
    readonly StreamWriter _json;
    readonly object _gate = new();
    bool _finished;

    public string RecordId { get; }
    public string TextPath { get; }
    public string JsonPath { get; }

    static readonly JsonSerializerOptions JsonOpt = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public EraseLog(string dir, DiskEntry d, bool dryRun)
    {
        Directory.CreateDirectory(dir);
        RecordId = Convert.ToHexString(RandomNumberGenerator.GetBytes(4));
        var model = new string((d.ExpectedModel.Length > 0 ? d.ExpectedModel : "disk")
            .Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        var name = $"{DateTime.Now:yyyyMMdd_HHmmss}_{model}_{RecordId}{(dryRun ? "_dryrun" : "")}";
        TextPath = Path.Combine(dir, name + ".log");
        JsonPath = Path.Combine(dir, name + ".jsonl");
        var utf8 = new UTF8Encoding(false);
        _text = new StreamWriter(new FileStream(TextPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), utf8) { AutoFlush = true };
        _json = new StreamWriter(new FileStream(JsonPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read), utf8) { AutoFlush = true };
    }

    static string Now() => DateTimeOffset.Now.ToString("yyyy-MM-ddTHH:mm:ss.fffzzz");

    public void Text(string line)
    {
        lock (_gate) { if (!_finished) _text.WriteLine($"{Now()} {line}"); }
    }

    public void Event(string type, object? data = null)
    {
        var obj = new Dictionary<string, object?> { ["ts"] = Now(), ["record"] = RecordId, ["type"] = type, ["data"] = data };
        lock (_gate) { if (!_finished) _json.WriteLine(JsonSerializer.Serialize(obj, JsonOpt)); }
    }

    /// <summary>JSON Lines を閉じて SHA-256（改ざんの目安・証明書の「ログの指紋」用）を計算し、テキストに書いて閉じる。</summary>
    public string Finish()
    {
        lock (_gate)
        {
            if (_finished) return "";
            _json.Dispose();
            string hash;
            using (var fs = File.OpenRead(JsonPath)) hash = Convert.ToHexString(SHA256.HashData(fs));
            _text.WriteLine($"{Now()} Log fingerprint (SHA-256 of {Path.GetFileName(JsonPath)}): {hash}");
            _text.Dispose();
            _finished = true;
            return hash;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_finished) return;
            _json.Dispose();
            _text.Dispose();
            _finished = true;
        }
    }
}
