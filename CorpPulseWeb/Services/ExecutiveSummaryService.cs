using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Beta.Messages;
using CorpPulseWeb.Models;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace CorpPulseWeb.Services;

public interface IExecutiveSummaryService
{
    /// <summary>Returns a 3-4 sentence CFO summary, or null when AI is not configured or the call fails.</summary>
    Task<string?> GenerateAsync(DashboardViewModel dashboard, CancellationToken ct = default);
}

/// <summary>Bound from the "Anthropic" config section. ApiKey must come from user-secrets or env vars.</summary>
public class AnthropicOptions
{
    public const string SectionName = "Anthropic";
    /// <summary>Off by default: when on, summary figures leave this computer. A key alone is not enough.</summary>
    public bool Enabled { get; set; }
    public string? ApiKey { get; set; }
    public string Model { get; set; } = "claude-opus-5-5";
    public int TimeoutSeconds { get; set; } = 60;
    public int CacheMinutes { get; set; } = 60;
}

public class ExecutiveSummaryService : IExecutiveSummaryService
{
    private const string SystemPrompt =
        "Sen bir B2B teknoloji şirketinin CFO'suna rapor veren kıdemli bir finansal analistsin. " +
        "Sana JSON olarak verilen özet finansal göstergeleri yorumla ve Türkçe, 3-4 cümlelik bir yönetici özeti yaz. " +
        "Ana soru şu: ciro artarken net kâr marjı neden eriyor ve nakit akışı neden tıkanıyor? " +
        "Yalnızca verilen rakamları kullan, yeni rakam uydurma. Tutarları ₺ ve yuvarlanmış (örn. 7,1 milyon ₺) yaz. " +
        "En büyük üç riski önem sırasına göre belirt ve son cümlede somut bir aksiyon öner. " +
        "Düz metin yaz: başlık, madde işareti veya markdown kullanma.";

    private readonly AnthropicOptions _options;
    private readonly IMemoryCache _cache;
    private readonly ILogger<ExecutiveSummaryService> _logger;

    public ExecutiveSummaryService(IOptions<AnthropicOptions> options, IMemoryCache cache,
                                   ILogger<ExecutiveSummaryService> logger)
    {
        _options = options.Value;
        _cache = cache;
        _logger = logger;
    }

    public async Task<string?> GenerateAsync(DashboardViewModel dashboard, CancellationToken ct = default)
    {
        // 0) Closed to the outside unless someone switches it on deliberately.
        if (!_options.Enabled)
        {
            _logger.LogInformation("AI summary skipped: Anthropic:Enabled is false.");
            return null;
        }

        // 1) No key -> feature is simply off. The dashboard must work without it.
        var apiKey = _options.ApiKey ?? Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogInformation("AI summary skipped: no Anthropic API key configured.");
            return null;
        }

        // 2) Same numbers -> same summary. Cache by a hash of the payload, so a page refresh
        //    doesn't trigger a new (paid, multi-second) API call, but changed data does.
        var factsJson = JsonSerializer.Serialize(BuildFacts(dashboard));
        var cacheKey = "ai-summary:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(factsJson)));
        if (_cache.TryGetValue(cacheKey, out string? cached))
            return cached;

        try
        {
            var client = new AnthropicClient
            {
                ApiKey = apiKey,
                Timeout = TimeSpan.FromSeconds(_options.TimeoutSeconds),
                MaxRetries = 1,
            };

            var response = await client.Beta.Messages.Create(new MessageCreateParams
            {
                Model = _options.Model,
                MaxTokens = 8000,       // includes adaptive thinking tokens; the visible answer is short
                OutputConfig = new BetaOutputConfig { Effort = Effort.Low },   // summarising given facts: low effort is enough
                // If a safety classifier declines, the API re-serves the request on a recommended
                // fallback model inside the same call instead of returning an empty refusal.
                Betas = ["server-side-fallback-2026-07-01"],
                Fallbacks = new Default(),
                System = SystemPrompt,
                Messages = [new BetaUserMessageParam
                {
                    Content = "NovaTech Bilişim A.Ş. son 12 ay göstergeleri (referans tarihi 2026-12-01):\n" + factsJson
                }],
            }, ct);

            if (response.StopReason == "refusal")
            {
                _logger.LogWarning("AI summary refused (category: {Category}).", response.StopDetails?.Category);
                return null;
            }

            var text = string.Join("\n", response.Content
                .Select(b => b.TryPickText(out var t) ? t.Text : null)
                .Where(s => !string.IsNullOrWhiteSpace(s))).Trim();
            if (text.Length == 0) return null;

            _cache.Set(cacheKey, text, TimeSpan.FromMinutes(_options.CacheMinutes));
            return text;
        }
        // Most specific first: each case is logged differently, but none may break the dashboard.
        catch (AnthropicUnauthorizedException)
        {
            _logger.LogError("AI summary failed: the Anthropic API key was rejected (401).");
        }
        catch (AnthropicRateLimitException)
        {
            _logger.LogWarning("AI summary skipped: Anthropic rate limit reached (429).");
        }
        catch (AnthropicApiException ex)
        {
            _logger.LogError(ex, "AI summary failed: Anthropic API error.");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or AnthropicIOException)
        {
            if (ct.IsCancellationRequested) throw;   // the user closed the page: real cancellation, not a failure
            _logger.LogWarning(ex, "AI summary failed: network error or timeout.");
        }
        return null;
    }

    /// <summary>
    /// Aggregate-only payload: no company names or other customer-level data leaves the system.
    /// Product names are catalogue data, not personal data.
    /// </summary>
    private static object BuildFacts(DashboardViewModel d) => new
    {
        netCiro = d.TotalNetRevenue,
        netKar = d.TotalNetProfit,
        genelMarjYuzde = d.OverallMarginPercent,
        urunSegmentKarlilik = d.Profitability.Select(p => new
        {
            urun = p.ProductName, segment = p.Segment, netCiro = p.NetRevenue,
            netKar = p.NetProfit, marjYuzde = p.ProfitMarginPercent, durum = p.FinancialStatus
        }),
        gecikmisAlacak = new
        {
            toplamTutar = d.TotalOverdueAmount,
            ciroyaOraniYuzde = d.OverdueShareOfRevenuePercent,
            musteriSayisi = d.OverdueReceivables.Count,
            faturaSayisi = d.OverdueReceivables.Sum(o => o.OverdueInvoiceCount),
            enUzunGecikmeGun = d.OverdueReceivables.Select(o => o.MaxDaysOverdue).DefaultIfEmpty(0).Max(),
            enBuyukUcMusterininPayiYuzde = d.TotalOverdueAmount == 0 ? 0 : Math.Round(
                d.OverdueReceivables.Take(3).Sum(o => o.TotalOverdueAmount) * 100 / d.TotalOverdueAmount, 1),
            segmentKirilimi = d.OverdueReceivables.GroupBy(o => o.Segment)
                .Select(g => new { segment = g.Key, tutar = g.Sum(o => o.TotalOverdueAmount), musteri = g.Count() })
        },
        musteriKaybi = new
        {
            toplamMusteri = d.ChurnRisks.Count,
            durumDagilimi = d.ChurnRisks.GroupBy(c => c.CustomerHealth)
                .Select(g => new { durum = g.Key, musteri = g.Count(), yillikCiro = g.Sum(c => c.TotalRevenueGenerated) })
        }
    };
}
