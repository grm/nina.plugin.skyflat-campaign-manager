using System.IO;
using NINA.Core.Model;
using NINA.Core.Utility;
using NINA.Image.ImageData;
using NINA.WPF.Base.Interfaces.Mediator;
using NINA.WPF.Base.Interfaces.ViewModel;
using SkyFlatCampaignManager.Core;

namespace NINA.Plugin.SkyFlatCampaignManager.Services;

/// <summary>
/// File-pattern tokens for NINA's image file pattern (Options › Imaging), e.g. a FLAT pattern
/// <c>SkyFlats\$$SFCMCAMPAIGN$$\$$FILTER$$\...</c>. Values come from the FITS headers SFCM writes
/// on every validated flat (<c>SFCMCAMP</c>, <c>SFCMKEY</c>, <c>SFCMMODE</c>), so they are correct
/// even for a save that completes after the session ended. Every other image gets
/// <see cref="NoCampaign"/>, so a pattern using these tokens never produces a literal "$$…$$" folder.
///
/// NINA 3.2 APIs: <c>IImageSaveMediator.BeforeFinalizeImageSaved</c> +
/// <c>BeforeFinalizeImageSavedEventArgs.AddImagePattern</c> (applied by <c>SaveToDisk</c>), and
/// <c>IOptionsVM.AddImagePattern</c> to list the tokens in the pattern editor.
/// </summary>
public static class SfcmImagePatterns
{
    public const string CampaignToken = "$$SFCMCAMPAIGN$$";
    public const string KeyToken = "$$SFCMKEY$$";
    public const string ModeToken = "$$SFCMMODE$$";
    public const string NoCampaign = "NoCampaign";

    private const string Category = PluginIdentity.DisplayName;
    private static readonly object Gate = new();
    private static bool _optionsRegistered;
    private static IImageSaveMediator? _subscribedTo;

    /// <summary>Lists the tokens (with example values) in NINA's file-pattern editor. Idempotent, never throws.</summary>
    public static void RegisterInOptions(IOptionsVM options)
    {
        lock (Gate)
        {
            if (_optionsRegistered) return;
            try
            {
                options.AddImagePattern(new ImagePattern(CampaignToken, "SFCM campaign id (changes only when a new campaign starts)", Category) { Value = "2026-12-04-default" });
                options.AddImagePattern(new ImagePattern(KeyToken, "SFCM campaign key", Category) { Value = "default" });
                options.AddImagePattern(new ImagePattern(ModeToken, "SFCM twilight: Evening or Morning", Category) { Value = "Evening" });
                _optionsRegistered = true;
            }
            catch (Exception ex)
            {
                Logger.Warning($"[{PluginIdentity.ShortName}] Could not register image patterns: {ex.Message}");
            }
        }
    }

    /// <summary>Subscribes the value provider to NINA's real save mediator once per process. Never throws.</summary>
    public static void EnsureSubscribed(IImageSaveMediator imageSaveMediator)
    {
        lock (Gate)
        {
            if (_subscribedTo is not null) return;
            try
            {
                imageSaveMediator.BeforeFinalizeImageSaved += OnBeforeFinalizeImageSaved;
                _subscribedTo = imageSaveMediator;
            }
            catch (Exception ex)
            {
                // The mediator may not have its handler registered yet while plugins load; the
                // sky-flat session host retries before acquiring.
                Logger.Debug($"[{PluginIdentity.ShortName}] Image pattern subscription deferred: {ex.Message}");
            }
        }
    }

    /// <summary>Token values for an image, from its generic FITS headers.</summary>
    public static (string Campaign, string Key, string Mode) ResolveValues(IEnumerable<IGenericMetaDataHeader>? headers)
    {
        string? Read(string key) => headers?
            .OfType<StringMetaDataHeader>()
            .FirstOrDefault(h => string.Equals(h.Key, key, StringComparison.OrdinalIgnoreCase))?
            .Value;

        var campaign = Read("SFCMCAMP");
        if (!string.Equals(Read("SFCMVAL"), "T", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(campaign))
        {
            return (NoCampaign, NoCampaign, NoCampaign);
        }

        return (Safe(campaign), Safe(Read("SFCMKEY") ?? NoCampaign), Safe(Read("SFCMMODE") ?? NoCampaign));
    }

    private static Task OnBeforeFinalizeImageSaved(object sender, BeforeFinalizeImageSavedEventArgs e)
    {
        try
        {
            var (campaign, key, mode) = ResolveValues(e.Image?.RawImageData?.MetaData?.GenericHeaders);
            e.AddImagePattern(new ImagePattern(CampaignToken, "SFCM campaign id", Category) { Value = campaign });
            e.AddImagePattern(new ImagePattern(KeyToken, "SFCM campaign key", Category) { Value = key });
            e.AddImagePattern(new ImagePattern(ModeToken, "SFCM twilight", Category) { Value = mode });
        }
        catch (Exception ex)
        {
            Logger.Warning($"[{PluginIdentity.ShortName}] Could not provide image pattern values: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    private static string Safe(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(value.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        return string.IsNullOrWhiteSpace(cleaned) ? NoCampaign : cleaned;
    }
}
