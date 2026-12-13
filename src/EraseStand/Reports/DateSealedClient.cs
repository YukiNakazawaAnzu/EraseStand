using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using EraseStand.Core;

namespace EraseStand.Reports;

/// <summary>
/// DateSealed（https://datesealed.com/）に記録の指紋（SHA-256）だけを登録する（8.2 DS-01〜06）。
/// 利用者が選び、送る値を確認したときだけ呼ぶ。起動時・バックグラウンドでは一切通信しない（ONL-07）。
/// </summary>
public static class DateSealedClient
{
    public const string Endpoint = "https://datesealed.com/api/v1/proofs";

    public static async Task<DateSealedProof> RegisterAsync(string sha256Hex, CancellationToken ct)
    {
        if (sha256Hex.Length != 64 || !sha256Hex.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid SHA-256.");
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue(AppInfo.Name, AppInfo.Version));
        var body = JsonSerializer.Serialize(new { sha256 = sha256Hex.ToLowerInvariant() });
        using var res = await http.PostAsync(Endpoint, new StringContent(body, Encoding.UTF8, "application/json"), ct);
        var text = await res.Content.ReadAsStringAsync(ct);
        if (res.StatusCode == (HttpStatusCode)429)
        {
            var retry = res.Headers.RetryAfter?.Delta is TimeSpan d ? $" (Retry-After {(int)d.TotalMinutes} min)" : "";
            throw new DateSealedException(Loc.T("DS_RateLimited") + retry);
        }
        if (!res.IsSuccessStatusCode)
            throw new DateSealedException($"HTTP {(int)res.StatusCode}: {Trim(text)}");

        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        string id = root.GetProperty("id").GetString() ?? "";
        string url = root.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
        string? tsa = root.TryGetProperty("tsa_time", out var t) ? t.GetString() : null;
        if (root.TryGetProperty("sha256", out var h) && h.GetString() is string echoed &&
            !string.Equals(echoed, sha256Hex, StringComparison.OrdinalIgnoreCase))
            throw new DateSealedException("The returned hash does not match.");
        if (id.Length == 0) throw new DateSealedException("No id in the response.");
        if (!url.StartsWith("https://datesealed.com/", StringComparison.Ordinal)) url = $"https://datesealed.com/c/{id}";
        return new DateSealedProof(id, url, tsa);
    }

    static string Trim(string s) => s.Length > 200 ? s[..200] + "…" : s;
}

public sealed class DateSealedException(string message) : Exception(message);
