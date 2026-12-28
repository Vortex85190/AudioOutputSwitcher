using AudioOutputSwitcher.Configuration;
using AudioOutputSwitcher.Features.AudioRouting;
using AudioOutputSwitcher.Features.Settings;
using IPA;
using IPA.Config.Stores;
using SiraUtil.Zenject;
using IPAConfig = IPA.Config.Config;
using IPALogger = IPA.Logging.Logger;

namespace AudioOutputSwitcher;

[Plugin(RuntimeOptions.SingleStartInit)]
public sealed class Plugin
{
    private readonly FpfcXrAudioPatcher? _xrPatcher;

    [Init]
    public Plugin(Zenjector zenjector, IPALogger logger, IPAConfig conf)
    {
        zenjector.UseLogger(logger);

        var config = conf.Generated<AudioOutputSwitcherConfig>();
        bool isFpfcFromArgs = AudioRoutingService.DetectFpfcFromArgs();

        logger.Info($"AudioOutputSwitcher initialized (StartupArgs={(isFpfcFromArgs ? "FPFC" : "VR")})");

        // XRGeneralSettings runs before Zenject's Location.App scene context initializes,
        // so the early-boot XR guard must be patched during [Init].
        if (isFpfcFromArgs && config.Enabled && config.DisableOpenXrInFpfc)
        {
            _xrPatcher = new FpfcXrAudioPatcher(logger, config);
            _xrPatcher.Install();
            _xrPatcher.DeinitializeXrIfLoaded();
        }

        zenjector.Install<AudioRoutingInstaller>(Location.App, config);
        zenjector.Install<SettingsInstaller>(Location.Menu);
    }

    [OnDisable]
    public void OnDisable() => _xrPatcher?.Uninstall();
}
