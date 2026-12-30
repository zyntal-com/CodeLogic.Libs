using System.Text;
using CL.DeviceProtocols.Protocols.ZWave.Core;
using CodeLogic.Core.Results;

namespace CL.DeviceProtocols.Protocols.ZWave.Cc.Application;

// Ported from zwave-js cc/src/cc/LanguageCC.ts (implemented version 1).

/// <summary>Language CC (0x89): the node's language (ISO 639-2) and optional country (ISO 3166-1).</summary>
public static class LanguageCc
{
    /// <summary>Set.</summary>
    public const byte Set = 0x01;
    /// <summary>Get.</summary>
    public const byte Get = 0x02;
    /// <summary>Report.</summary>
    public const byte Report = 0x03;

    /// <summary>"language".</summary>
    public static ValueId Language(byte endpoint = 0) => new(CommandClasses.Language, endpoint, "language");
    /// <summary>"country".</summary>
    public static ValueId Country(byte endpoint = 0) => new(CommandClasses.Language, endpoint, "country");

    /// <summary>The definition (no set-value API, like zwave-js).</summary>
    public static CcDefinition Definition { get; } = new(CommandClasses.Language, 1, new Dictionary<byte, CcParser>
    {
        [Set] = (f, _) =>
        {
            var (language, country) = ParseCodes(f);
            return new LanguageSet(language, country);
        },
        [Get] = (_, _) => new LanguageGet(),
        [Report] = (f, _) =>
        {
            var (language, country) = ParseCodes(f);
            return new LanguageReport(language, country);
        },
    })
    {
        Interviewer = new RefreshOnlyInterviewer(async (ctx, ct) =>
        {
            ctx.Log("requesting language setting...");
            var resp = await ctx.GetAsync(new LanguageGet(), ct);
            if (resp.IsSuccess)
                ctx.Log($"received current language setting: {resp.Value!.Language}{(resp.Value.Country is { } c ? "-" + c : "")}");
            return Result.Success();
        }),
    };

    private static (string Language, string? Country) ParseCodes(CcFrame frame)
    {
        var p = frame.Payload.Span;
        if (p.Length < 3) throw new PayloadTooShortException(3, p.Length);
        var language = Encoding.Latin1.GetString(p[..3]);
        if (language.ToLowerInvariant() != language) throw new ArgumentException("The language code must be lowercase.");
        string? country = null;
        if (p.Length >= 5)
        {
            country = Encoding.Latin1.GetString(p[3..5]);
            if (country.ToUpperInvariant() != country) throw new ArgumentException("The country code must be uppercase.");
        }
        // Strip only after validating, so the checks apply to the original codes
        language = Group2Text.StripControlCharacters(language);
        if (!string.IsNullOrEmpty(country)) country = Group2Text.StripControlCharacters(country);
        return (language, country);
    }
}

/// <summary>Sets the language.</summary>
public sealed class LanguageSet : CommandClass
{
    /// <summary>Creates the command; throws <see cref="ArgumentException"/> for malformed codes.</summary>
    /// <param name="language">3-letter lowercase ISO 639-2 code.</param>
    /// <param name="country">2-letter uppercase ISO 3166-1 code.</param>
    public LanguageSet(string language, string? country = null)
    {
        if (language.Length != 3 || language.ToLowerInvariant() != language)
            throw new ArgumentException("language must be a 3 digit (lowercase) code according to ISO 639-2", nameof(language));
        if (country is not null && (country.Length != 2 || country.ToUpperInvariant() != country))
            throw new ArgumentException("country must be a 2 digit (uppercase) code according to ISO 3166-1", nameof(country));
        Language = language;
        Country = country;
    }

    /// <summary>Language code.</summary>
    public string Language { get; }

    /// <summary>Country code.</summary>
    public string? Country { get; }

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Language;

    /// <inheritdoc/>
    public override byte Command => LanguageCc.Set;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context)
    {
        writer.Bytes(Encoding.ASCII.GetBytes(Language));
        if (!string.IsNullOrEmpty(Country)) writer.Bytes(Encoding.ASCII.GetBytes(Country));
    }
}

/// <summary>Asks for the language.</summary>
public sealed class LanguageGet : CcGet<LanguageReport>
{
    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Language;

    /// <inheritdoc/>
    public override byte Command => LanguageCc.Get;
}

/// <summary>The language.</summary>
/// <param name="language">Language code.</param>
/// <param name="country">Country code, when given.</param>
public sealed class LanguageReport(string language, string? country) : CommandClass
{
    /// <summary>Language code.</summary>
    public string Language => language;

    /// <summary>Country code.</summary>
    public string? Country => country;

    /// <inheritdoc/>
    public override CommandClasses Cc => CommandClasses.Language;

    /// <inheritdoc/>
    public override byte Command => LanguageCc.Report;

    /// <inheritdoc/>
    protected override void WritePayload(PayloadWriter writer, CcContext context) => writer.Bytes(Encoding.ASCII.GetBytes(language + (country ?? "")));

    /// <inheritdoc/>
    public override IEnumerable<ValueUpdate> GetValues()
    {
        yield return new ValueUpdate(Value("language"), language, new ValueMetadata { Kind = ValueKind.String, Label = "Language code" });
        // Undefined values are not persisted by zwave-js
        if (country is not null) yield return new ValueUpdate(Value("country"), country,new ValueMetadata { Kind = ValueKind.String, Label = "Country code" });
    }
}
