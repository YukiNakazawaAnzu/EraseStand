using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EraseStand.Core;
using QRCoder;

namespace EraseStand.Reports;

/// <summary>描いた画像（PNG と、PDF 用の RGB）とリンクの位置。</summary>
public sealed class RenderedImage
{
    public required byte[] Png { get; init; }
    public required byte[] Rgb { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public required List<LinkArea> Links { get; init; }
}

/// <summary>
/// 消去証明書（8 章）と SMART 画像（SMT-05：独自デザインの表、1080px 幅と 2 倍）を WPF で描いて画像にする。
/// UI スレッド（STA）で呼ぶこと。
/// </summary>
public sealed class ReportRender
{
    public const double Width = 1080;

    static readonly Brush Ink = Solid("#1F2933");
    static readonly Brush Sub = Solid("#52606D");
    static readonly Brush Line = Solid("#D9E2EC");
    static readonly Brush Band = Solid("#F0F4F8");
    static readonly Brush Accent = Solid("#2F6FB0");
    static readonly Brush PassBg = Solid("#E3F4E6"), PassFg = Solid("#1E6B34");
    static readonly Brush BadBg = Solid("#FDE7E7"), BadFg = Solid("#A51D1D");
    static readonly Brush DryBg = Solid("#E8F1FF"), DryFg = Solid("#1D4F91");
    static readonly Brush GrayBg = Solid("#ECECEC");
    static readonly Brush CautionFg = Solid("#9A6700");

    static Brush Solid(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    readonly CultureInfo _c;
    readonly FontFamily _font;
    readonly List<(FrameworkElement el, string url)> _links = new();

    public ReportRender(CultureInfo c)
    {
        _c = c;
        _font = new FontFamily(c.TwoLetterISOLanguageName == "ja"
            ? "Yu Gothic UI, Meiryo UI, Meiryo, Segoe UI"
            : "Segoe UI, Yu Gothic UI, Meiryo UI");
    }

    string T(string key) => Loc.T(_c, key);
    string F(string key, params object?[] a) => Loc.F(_c, key, a);

    // ------------------------------------------------------------------ 証明書

    /// <param name="full">true：控え用（識別番号を全桁）</param>
    public RenderedImage Certificate(ReportInput x, string recordSha256, DateSealedProof? proof, bool full, double scale)
    {
        _links.Clear();
        var o = x.Outcome;
        var root = Page();
        var body = (StackPanel)root.Child;

        // 見出し
        var head = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var titleStack = new StackPanel();
        titleStack.Children.Add(Text(AppInfo.Name, 18, FontWeights.SemiBold, Accent));
        titleStack.Children.Add(Text(T(x.Options.DryRun ? "Rep_DryTitle" : "Rep_CertTitle"), 40, FontWeights.Bold, Ink));
        head.Children.Add(titleStack);
        var noStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
        noStack.Children.Add(Text(T("Rep_CertNo"), 15, FontWeights.Normal, Sub, TextAlignment.Right));
        noStack.Children.Add(Text(x.CertificateNo, 22, FontWeights.Bold, Ink, TextAlignment.Right, mono: true));
        Grid.SetColumn(noStack, 1);
        head.Children.Add(noStack);
        body.Children.Add(head);
        body.Children.Add(Rule(3, Accent));

        if (full) body.Children.Add(Banner(T("Rep_PrivateBanner"), BadBg, BadFg));
        if (x.Options.DryRun) body.Children.Add(Banner(T("Rep_DryRunBanner"), DryBg, DryFg));

        // 結果
        var (rbg, rfg) = o.Result switch
        {
            EraseResult.Passed => (PassBg, PassFg),
            EraseResult.DryRunCompleted or EraseResult.WrittenUnverified => (DryBg, DryFg),
            EraseResult.Cancelled => (GrayBg, Ink),
            _ => (BadBg, BadFg),
        };
        string resultKey = o.Result == EraseResult.Passed && x.Options.Verify == VerifyMode.Sample10 ? "Rep_Result_Passed_Sample" : "Rep_Result_" + o.Result;
        var res = new Border { Background = rbg, Padding = new Thickness(18, 12, 18, 12), Margin = new Thickness(0, 14, 0, 6), CornerRadius = new CornerRadius(6) };
        var resStack = new StackPanel();
        resStack.Children.Add(Text(T("Rep_Result"), 15, FontWeights.SemiBold, rfg));
        resStack.Children.Add(Text(T(resultKey), 26, FontWeights.Bold, rfg));
        res.Child = resStack;
        body.Children.Add(res);

        // 実施
        body.Children.Add(Section(T("Rep_SecWork")));
        body.Children.Add(Row(T("Rep_Operator"), string.IsNullOrWhiteSpace(x.OperatorName) ? T("Rep_OperatorBlank") : x.OperatorName!.Trim()));
        body.Children.Add(Row(T("Rep_Started"), RFmt.Date(_c, o.StartedAt)));
        body.Children.Add(Row(T("Rep_Ended"), RFmt.Date(_c, o.EndedAt)));
        body.Children.Add(Row(T("Rep_Elapsed"), RFmt.Duration(o.Elapsed)));

        // 媒体
        body.Children.Add(Section(T("Rep_SecMedia")));
        if (x.Vendor.Length > 0) body.Children.Add(Row(T("Rep_Vendor"), x.Vendor));
        body.Children.Add(Row(T("Rep_Model"), x.Model));
        body.Children.Add(Row(T("Rep_Capacity"), RFmt.Capacity(_c, x.Disk.Size)));
        body.Children.Add(Row(T("Rep_Type"), $"{x.MediaType()} / {Fmt.BusName(x.Disk.BusTypeCode)}"));
        body.Children.Add(Row(T("Rep_Firmware"), x.Firmware.Length > 0 ? x.Firmware : "—"));
        body.Children.Add(Row(T("Rep_Serial"), x.MaskId(x.Serial, full) is { Length: > 0 } s ? s : "—", mono: full || x.Mask == MaskMode.KeepLast4));
        if (x.Wwn.Length > 0) body.Children.Add(Row(T("Rep_Wwn"), x.MaskId(x.Wwn, full), mono: true));

        // 方式
        body.Children.Add(Section(T("Rep_SecMethod")));
        body.Children.Add(Row(T("Rep_MethodLabel"), x.Options.DryRun ? T("Rep_MethodDry") : T("Rep_MethodValue")));
        body.Children.Add(Row(T("Rep_Pattern"), x.Options.Pattern == PatternKind.Random ? F("Rep_PatternRandom", x.Options.Seed.ToString("X16")) : T("Rep_PatternZero")));
        body.Children.Add(Row(T("Rep_Verify"), x.Options.DryRun || x.Options.Verify == VerifyMode.Full ? T("Rep_VerifyFull") : x.Options.Verify == VerifyMode.Sample10 ? T("Rep_VerifySample") : T("Rep_VerifyNone")));
        body.Children.Add(Row(T("Rep_Hpa"), T("Rep_HpaValue")));

        // 結果の詳細
        body.Children.Add(Section(T("Rep_SecResult")));
        body.Children.Add(Row(T("Rep_Written"), RFmt.Capacity(_c, o.BytesWritten)));
        body.Children.Add(Row(T("Rep_Verified"), RFmt.Capacity(_c, o.BytesVerified)));
        body.Children.Add(Row(T("Rep_Errors"), F("Rep_ErrorsValue", o.WriteErrorSectors, o.ReadErrorSectors, o.MismatchSectors)));

        // SMART（要約）
        body.Children.Add(Section(T("Rep_SecSmart")));
        body.Children.Add(SmartSummaryTable(o.SmartBefore, o.SmartAfter, compact: true));

        // ツールと指紋
        body.Children.Add(Section(T("Rep_SecFingerprint")));
        body.Children.Add(Row(T("Rep_Tool"), $"{AppInfo.Name} {AppInfo.Version}"));
        body.Children.Add(Row(T("Rep_LogHash"), Hash(o.LogSha256), mono: true, size: 15));
        body.Children.Add(Row(T("Rep_RecordHash"), Hash(recordSha256), mono: true, size: 15));

        // 確認用のリンク（URL の文字と QR の両方。QR に識別番号は入れない）
        body.Children.Add(Section(T("Rep_SecCheck")));
        var links = new UniformGrid { Columns = proof is null ? 1 : 2, Margin = new Thickness(0, 4, 0, 0) };
        if (proof is not null)
            links.Children.Add(QrBlock(T("Rep_DateSealed"), proof.Url,
                F("Rep_DateSealedNote", proof.TsaTime is { Length: > 0 } t && DateTimeOffset.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
                    ? RFmt.Date(_c, dt.ToLocalTime()) : "—")));
        links.Children.Add(QrBlock(T("Rep_DistPage"), AppInfo.DistributionUrl, T("Rep_DistNote")));
        body.Children.Add(links);

        // 注記
        body.Children.Add(Section(T("Rep_SecNotes")));
        body.Children.Add(Text(T("Rep_Notes")
            + (!x.Options.DryRun && x.Options.Verify == VerifyMode.None ? "\n" + T("Rep_NoVerifyNote") : "")
            + (full ? "" : "\n" + T(x.Mask == MaskMode.All ? "Rep_MaskNote" : "Rep_MaskNoteLast4")), 15, FontWeights.Normal, Sub));
        body.Children.Add(Footer());

        return Render(root, scale);
    }

    static string Hash(string h) => h.Length == 64 ? $"{h[..32]}\n{h[32..]}" : (h.Length > 0 ? h : "—");

    // ------------------------------------------------------------------ SMART 画像

    public RenderedImage SmartImage(ReportInput x, double scale)
    {
        _links.Clear();
        var before = x.Outcome.SmartBefore;
        var after = x.Outcome.SmartAfter;
        var root = Page();
        var body = (StackPanel)root.Child;

        var head = new StackPanel { Margin = new Thickness(0, 0, 0, 14) };
        head.Children.Add(Text(AppInfo.Name, 18, FontWeights.SemiBold, Accent));
        head.Children.Add(Text(T("Rep_SmartTitle"), 40, FontWeights.Bold, Ink));
        body.Children.Add(head);
        body.Children.Add(Rule(3, Accent));
        if (x.Options.DryRun) body.Children.Add(Banner(T("Rep_SmartDryNote"), DryBg, DryFg));

        body.Children.Add(Section(T("Rep_SecMedia")));
        body.Children.Add(Row(T("Rep_Model"), x.Model));
        body.Children.Add(Row(T("Rep_Firmware"), x.Firmware.Length > 0 ? x.Firmware : "—"));
        body.Children.Add(Row(T("Rep_Capacity"), RFmt.Capacity(_c, x.Disk.Size)));
        body.Children.Add(Row(T("Rep_Type"), $"{x.MediaType()} / {Fmt.BusName(x.Disk.BusTypeCode)}" +
            (before?.RotationRate is int rpm && rpm > 0 ? $" / {rpm.ToString("N0", _c)} rpm" : "")));
        body.Children.Add(Row(T("Rep_Serial"), x.MaskId(x.Serial, false) is { Length: > 0 } s ? s : "—", mono: x.Mask == MaskMode.KeepLast4));
        if (x.Wwn.Length > 0) body.Children.Add(Row(T("Rep_Wwn"), x.MaskId(x.Wwn, false), mono: true));
        var method = (after is { Available: true } ? after : before)?.Method;
        if (method is { Length: > 0 }) body.Children.Add(Row(T("Rep_SmartMethod"), method));

        body.Children.Add(Section(T("Rep_SecSmartSummary")));
        if (before is not { Available: true } && after is not { Available: true })
        {
            body.Children.Add(Banner(T("Rep_SmartUnavailable"), GrayBg, Ink));
            var err = before?.Error ?? after?.Error;
            if (err is { Length: > 0 }) body.Children.Add(Text(err, 13, FontWeights.Normal, Sub));
        }
        else
        {
            body.Children.Add(SmartSummaryTable(before, after, compact: false));
            var attrs = (after is { Available: true, Kind: SmartKind.Ata } ? after : before is { Available: true, Kind: SmartKind.Ata } ? before : null);
            if (attrs is not null && attrs.Attributes.Count > 0)
            {
                body.Children.Add(Section(T("Rep_Attributes")));
                body.Children.Add(AttributeTable(attrs, before is { Available: true, Kind: SmartKind.Ata } && attrs != before ? before : null));
            }
        }

        body.Children.Add(Section(T("Rep_SecNotes")));
        body.Children.Add(Text(T("Rep_SmartNote") + "\n" + T(x.Mask == MaskMode.All ? "Rep_MaskNote" : "Rep_MaskNoteLast4"), 15, FontWeights.Normal, Sub));
        body.Children.Add(Footer());
        return Render(root, scale);
    }

    FrameworkElement SmartSummaryTable(SmartReport? b, SmartReport? a, bool compact)
    {
        var rows = new List<(string label, string before, string after, bool warn)>();
        string V(SmartReport? r, Func<SmartReport, string> f) => r is { Available: true } ? f(r) : T("Rep_SmartNA");
        string Health(SmartReport r) => T("Rep_Health_" + r.Health);
        var kind = (a is { Available: true } ? a : b)?.Kind ?? SmartKind.None;
        if (!compact) rows.Add((T("Rep_Retrieved"), b is null ? "—" : RFmt.Date(_c, b.RetrievedAt), a is null ? "—" : RFmt.Date(_c, a.RetrievedAt), false));
        rows.Add((T("Rep_Health"), V(b, Health), V(a, Health),
            (b?.Health ?? SmartHealth.Good) is SmartHealth.Caution or SmartHealth.Bad || (a?.Health ?? SmartHealth.Good) is SmartHealth.Caution or SmartHealth.Bad));
        rows.Add((T("Rep_PowerOnHours"), V(b, r => F("Rep_HoursValue", RFmt.N(_c, r.PowerOnHours))), V(a, r => F("Rep_HoursValue", RFmt.N(_c, r.PowerOnHours))), false));
        rows.Add((T("Rep_PowerCycles"), V(b, r => RFmt.N(_c, r.PowerCycles)), V(a, r => RFmt.N(_c, r.PowerCycles)), false));
        if (!compact) rows.Add((T("Rep_Temperature"), V(b, r => r.TemperatureC is int t ? $"{t} °C" : "—"), V(a, r => r.TemperatureC is int t ? $"{t} °C" : "—"), false));
        if (kind == SmartKind.Ata)
        {
            rows.Add((T("Rep_Reallocated"), V(b, r => RFmt.N(_c, r.Reallocated)), V(a, r => RFmt.N(_c, r.Reallocated)), (b?.Reallocated ?? 0) > 0 || (a?.Reallocated ?? 0) > 0));
            rows.Add((T("Rep_Pending"), V(b, r => RFmt.N(_c, r.Pending)), V(a, r => RFmt.N(_c, r.Pending)), (b?.Pending ?? 0) > 0 || (a?.Pending ?? 0) > 0));
            rows.Add((T("Rep_Uncorrectable"), V(b, r => RFmt.N(_c, r.Uncorrectable)), V(a, r => RFmt.N(_c, r.Uncorrectable)), (b?.Uncorrectable ?? 0) > 0 || (a?.Uncorrectable ?? 0) > 0));
            if (!compact) rows.Add((T("Rep_Crc"), V(b, r => RFmt.N(_c, r.CrcErrors)), V(a, r => RFmt.N(_c, r.CrcErrors)), false));
        }
        else if (kind == SmartKind.Nvme)
        {
            rows.Add((T("Rep_PercentUsed"), V(b, r => r.PercentageUsed is int p ? $"{p} %" : "—"), V(a, r => r.PercentageUsed is int p ? $"{p} %" : "—"), false));
            rows.Add((T("Rep_Spare"), V(b, r => $"{r.AvailableSpare} % ({r.SpareThreshold} %)"), V(a, r => $"{r.AvailableSpare} % ({r.SpareThreshold} %)"), false));
            rows.Add((T("Rep_MediaErrors"), V(b, r => RFmt.N(_c, r.MediaErrors)), V(a, r => RFmt.N(_c, r.MediaErrors)), (b?.MediaErrors ?? 0) > 0 || (a?.MediaErrors ?? 0) > 0));
            if (!compact) rows.Add((T("Rep_DataWritten"), V(b, r => DataUnits(r.DataUnitsWritten)), V(a, r => DataUnits(r.DataUnitsWritten)), false));
        }

        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(compact ? 300 : 340) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int row = 0;
        void Add(string a1, string a2, string a3, bool header, bool warn)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var cells = new[] { a1, a2, a3 };
            for (int i = 0; i < 3; i++)
            {
                var cell = new Border
                {
                    Background = header ? Band : Brushes.Transparent,
                    BorderBrush = Line,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(10, 6, 10, 6),
                    Child = Text(cells[i], header ? 15 : 17, header || i == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                        header ? Sub : (warn && i > 0 ? CautionFg : Ink)),
                };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, i);
                g.Children.Add(cell);
            }
            row++;
        }
        Add(T("Rep_Item"), T("Rep_Before"), T("Rep_After"), header: true, warn: false);
        foreach (var r in rows) Add(r.label, r.before, r.after, header: false, r.warn);
        return g;
    }

    string DataUnits(ulong? units)
    {
        if (units is not ulong u) return "—";
        double bytes = u * 512000.0;
        return bytes >= 1e12 ? $"{(bytes / 1e12).ToString("N2", _c)} TB" : $"{(bytes / 1e9).ToString("N1", _c)} GB";
    }

    FrameworkElement AttributeTable(SmartReport r, SmartReport? before)
    {
        var widths = new[] { 70.0, -1, 80, 80, 100, 210 };
        var g = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        foreach (var w in widths)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = w < 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
        int row = 0;
        void Add(string[] cells, bool header, bool key, bool warn)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int i = 0; i < cells.Length; i++)
            {
                var cell = new Border
                {
                    Background = header ? Band : (key ? Solid("#F7FAFC") : Brushes.Transparent),
                    BorderBrush = Line,
                    BorderThickness = new Thickness(0, 0, 0, 1),
                    Padding = new Thickness(8, 4, 8, 4),
                    Child = Text(cells[i], header ? 14 : 15, header || key ? FontWeights.SemiBold : FontWeights.Normal,
                        header ? Sub : (warn ? CautionFg : Ink), i >= 2 ? TextAlignment.Right : TextAlignment.Left, mono: !header && (i == 0 || i >= 2)),
                };
                Grid.SetRow(cell, row);
                Grid.SetColumn(cell, i);
                g.Children.Add(cell);
            }
            row++;
        }
        Add(new[] { T("Rep_ColId"), T("Rep_ColName"), T("Rep_ColCur"), T("Rep_ColWorst"), T("Rep_ColThr"), T("Rep_ColRaw") }, true, false, false);
        foreach (var a in r.Attributes)
        {
            var prev = before?.Attributes.FirstOrDefault(p => p.Id == a.Id);
            string raw = prev is not null && RawValue(prev) != RawValue(a) ? $"{RawText(prev)} → {RawText(a)}" : RawText(a);
            bool warn = (a.Threshold is byte th && th > 0 && th < 0xFE && a.Current <= th) ||
                        (a.Id is 0x05 or 0xC5 or 0xC6 && (a.Raw & 0xFFFF) > 0);
            Add(new[] { a.Id.ToString("X2"), a.Name, a.Current.ToString(), a.Worst.ToString(), a.Threshold?.ToString() ?? "—", raw },
                false, SmartNames.IsKey(a.Id), warn);
        }
        return g;
    }

    /// <summary>生の値の見せ方：温度は下位 1 バイト、時間・回数は下位 32 ビット、セクタ数は下位 16 ビット（smartctl の既定に近い形）。</summary>
    static ulong RawValue(SmartAttribute a) => a.Id switch
    {
        0xC2 or 0xBE => a.Raw & 0xFF,
        0x09 or 0x0C or 0xC7 => a.Raw & 0xFFFFFFFF,
        0x05 or 0xC5 or 0xC6 => a.Raw & 0xFFFF,
        _ => a.Raw,
    };

    string RawText(SmartAttribute a) => a.Id is 0xC2 or 0xBE ? $"{RawValue(a)} °C" : RawValue(a).ToString("N0", _c);

    // ------------------------------------------------------------------ 部品

    Border Page()
    {
        var b = new Border
        {
            Width = Width,
            Background = Brushes.White,
            Padding = new Thickness(56, 48, 56, 40),
            Child = new StackPanel(),
        };
        TextOptions.SetTextFormattingMode(b, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(b, TextRenderingMode.Grayscale);
        TextElement.SetFontFamily(b, _font);
        return b;
    }

    TextBlock Text(string s, double size, FontWeight weight, Brush fg, TextAlignment align = TextAlignment.Left, bool mono = false) => new()
    {
        Text = s,
        FontSize = size,
        FontWeight = weight,
        Foreground = fg,
        TextAlignment = align,
        TextWrapping = TextWrapping.Wrap,
        FontFamily = mono ? new FontFamily("Consolas, " + _font.Source) : _font,
        LineHeight = size * 1.45,
    };

    static Border Rule(double h, Brush b) => new() { Height = h, Background = b, Margin = new Thickness(0, 0, 0, 4) };

    Border Banner(string s, Brush bg, Brush fg) => new()
    {
        Background = bg,
        Padding = new Thickness(16, 10, 16, 10),
        Margin = new Thickness(0, 12, 0, 0),
        CornerRadius = new CornerRadius(6),
        Child = Text(s, 17, FontWeights.SemiBold, fg),
    };

    FrameworkElement Section(string title)
    {
        var sp = new StackPanel { Margin = new Thickness(0, 20, 0, 2) };
        sp.Children.Add(Text(title, 19, FontWeights.Bold, Accent));
        sp.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 4, 0, 0) });
        return sp;
    }

    FrameworkElement Row(string label, string value, bool mono = false, double size = 17)
    {
        var g = new Grid { Margin = new Thickness(0, 5, 0, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.Children.Add(Text(label, 16, FontWeights.SemiBold, Sub));
        var v = Text(value, size, FontWeights.Normal, Ink, mono: mono);
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return g;
    }

    FrameworkElement QrBlock(string title, string url, string note)
    {
        var g = new Grid { Margin = new Thickness(0, 8, 16, 0) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var qr = Qr(url, 140);
        g.Children.Add(qr);
        var sp = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(Text(title, 17, FontWeights.Bold, Ink));
        var link = Text(url, 15, FontWeights.SemiBold, Accent, mono: true);
        sp.Children.Add(link);
        sp.Children.Add(Text(note, 14, FontWeights.Normal, Sub));
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);
        _links.Add((link, url));
        _links.Add((qr, url));
        return g;
    }

    static FrameworkElement Qr(string text, double size)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var m = data.ModuleMatrix;
        int n = m.Count;
        var geo = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                if (m[y][x]) geo.Children.Add(new RectangleGeometry(new Rect(x, y, 1, 1)));
        geo.Freeze();
        var dg = new DrawingGroup();
        dg.Children.Add(new GeometryDrawing(Brushes.White, null, new RectangleGeometry(new Rect(0, 0, n, n))));
        dg.Children.Add(new GeometryDrawing(Brushes.Black, null, geo));
        dg.Freeze();
        var img = new Image { Source = new DrawingImage(dg), Width = size, Height = size, Stretch = Stretch.Fill };
        RenderOptions.SetEdgeMode(img, EdgeMode.Aliased);
        return img;
    }

    FrameworkElement Footer()
    {
        var sp = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
        sp.Children.Add(new Border { Height = 1, Background = Line, Margin = new Thickness(0, 0, 0, 8) });
        sp.Children.Add(Text(F("Rep_Footer", AppInfo.Name, AppInfo.Version, AppInfo.DistributionUrl), 13, FontWeights.Normal, Sub));
        return sp;
    }

    RenderedImage Render(Border root, double scale)
    {
        root.Measure(new Size(Width, double.PositiveInfinity));
        root.Arrange(new Rect(0, 0, Width, root.DesiredSize.Height));
        root.UpdateLayout();
        double h = Math.Ceiling(root.ActualHeight);
        int pw = (int)Math.Round(Width * scale), ph = (int)Math.Round(h * scale);
        var rtb = new RenderTargetBitmap(pw, ph, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        rtb.Render(root);
        rtb.Freeze();

        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        byte[] png;
        using (var ms = new MemoryStream()) { enc.Save(ms); png = ms.ToArray(); }

        var bgra = new byte[pw * ph * 4];
        rtb.CopyPixels(bgra, pw * 4, 0);
        var rgb = new byte[pw * ph * 3];
        for (int i = 0, j = 0; i < bgra.Length; i += 4, j += 3)
        {
            // 背景は白なので、半透明の画素は白と合成する
            int a = bgra[i + 3];
            rgb[j] = (byte)(bgra[i + 2] + (255 - a));
            rgb[j + 1] = (byte)(bgra[i + 1] + (255 - a));
            rgb[j + 2] = (byte)(bgra[i] + (255 - a));
        }

        var links = new List<LinkArea>();
        foreach (var (el, url) in _links)
        {
            var r = el.TransformToAncestor(root).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));
            links.Add(new LinkArea(r.X * scale, r.Y * scale, r.Width * scale, r.Height * scale, url));
        }
        return new RenderedImage { Png = png, Rgb = rgb, Width = pw, Height = ph, Links = links };
    }
}
