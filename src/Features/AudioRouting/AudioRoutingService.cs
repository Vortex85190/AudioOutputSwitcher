using AudioOutputSwitcher.Configuration;
using SiraUtil.Logging;
using UnityEngine;
using UnityEngine.XR.Management;
using Zenject;

namespace AudioOutputSwitcher.Features.AudioRouting;

internal sealed class AudioRoutingService(
    AudioOutputSwitcherConfig config,
    WindowsAudioRouter router,
    SiraLog log) : IInitializable
{
    public bool IsFpfcMode { get; private set; } = DetectFpfcFromArgs();
    public string LastStatusMessage { get; private set; } = "Prêt.";

    public void Initialize()
    {
        if (config.Enabled)
        {
            ApplyForCurrentMode(allowUnityReset: config.ResetUnityAudioOnSwitch, isStartup: true);
        }
    }

    public static bool DetectFpfcFromArgs()
    {
        try
        {
            return Environment.GetCommandLineArgs().Any(arg =>
                arg.Equals("fpfc", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("--fpfc", StringComparison.OrdinalIgnoreCase) ||
                arg.Equals("-fpfc", StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<AudioDeviceInfo> GetActivePlaybackDevices() => router.GetActivePlaybackDevices();

    public void RefreshEffectiveMode()
    {
        if (DetectFpfcFromArgs())
        {
            IsFpfcMode = true;
            return;
        }

        try
        {
            if (XRGeneralSettings.Instance?.Manager is { activeLoader: null })
                IsFpfcMode = true;
        }
        catch
        {
        }
    }

    public void ApplyForCurrentMode(bool allowUnityReset, bool isStartup = false)
    {
        RefreshEffectiveMode();
        bool xrDeinitialized = TryDeinitializeXrInFpfc();

        string targetName = IsFpfcMode ? config.FpfcDeviceName : config.VrDeviceName;
        string modeStr = IsFpfcMode ? "FPFC" : "VR";

        if (string.IsNullOrWhiteSpace(targetName) ||
            string.Equals(targetName, AudioOutputSwitcherConfig.WindowsDefaultOption, StringComparison.OrdinalIgnoreCase))
        {
            // In VR mode on startup with "Windows Default", leave Oculus/OpenXR audio untouched
            // so AudioSettings.Reset() does not drop the headset's XR_OCULUS_audio_device_guid route.
            if (isStartup && !IsFpfcMode)
            {
                LastStatusMessage = "[VR] Sortie : Par défaut Windows (natif VR conservé)";
                log.Info(LastStatusMessage);
                return;
            }

            if (router.TrySetBeatSaberOutputDevice(null, out string err))
            {
                LastStatusMessage = $"[{modeStr}] Sortie : Par défaut Windows";
                log.Info(LastStatusMessage);
                if (allowUnityReset || xrDeinitialized)
                    ResetUnityAudio();
            }
            else
            {
                LastStatusMessage = $"Erreur routage audio : {err}";
                log.Warn(LastStatusMessage);
                if (xrDeinitialized)
                    ResetUnityAudio();
            }

            return;
        }

        var devices = router.GetActivePlaybackDevices();
        var match = devices.FirstOrDefault(d =>
            string.Equals(d.FriendlyName, targetName, StringComparison.OrdinalIgnoreCase))
            ?? devices.FirstOrDefault(d =>
                d.FriendlyName.IndexOf(targetName, StringComparison.OrdinalIgnoreCase) >= 0);

        if (match is null)
        {
            LastStatusMessage = $"[{modeStr}] Périphérique introuvable : {targetName}";
            log.Warn(LastStatusMessage);
            return;
        }

        if (router.TrySetBeatSaberOutputDevice(match.Id, out string routeErr))
        {
            LastStatusMessage = $"[{modeStr}] Sortie : {match.FriendlyName}";
            log.Info(LastStatusMessage);
            if (allowUnityReset || xrDeinitialized)
                ResetUnityAudio();
        }
        else
        {
            LastStatusMessage = $"Erreur routage audio : {routeErr}";
            log.Warn(LastStatusMessage);
            if (xrDeinitialized)
                ResetUnityAudio();
        }
    }

    private bool TryDeinitializeXrInFpfc()
    {
        if (!IsFpfcMode || !config.Enabled || !config.DisableOpenXrInFpfc)
            return false;

        try
        {
            var mgr = XRGeneralSettings.Instance?.Manager;
            if (mgr?.activeLoader is null)
                return false;

            string loaderName = mgr.activeLoader.name;
            log.Info($"FPFC mode: deinitializing active XR loader '{loaderName}' so Oculus OpenXR does not hijack audio...");
            try
            {
                mgr.StopSubsystems();
            }
            catch (Exception ex)
            {
                log.Debug($"StopSubsystems warning: {ex.Message}");
            }

            mgr.DeinitializeLoader();
            log.Info($"FPFC mode: XR loader '{loaderName}' deinitialized.");
            return true;
        }
        catch (Exception ex)
        {
            log.Warn($"TryDeinitializeXrInFpfc warning: {ex.Message}");
            return false;
        }
    }

    private void ResetUnityAudio()
    {
        try
        {
            var audioConfig = AudioSettings.GetConfiguration();
            AudioSettings.Reset(audioConfig);
            log.Debug("Unity AudioSettings.Reset() applied.");
        }
        catch (Exception ex)
        {
            log.Warn($"AudioSettings.Reset failed: {ex.Message}");
        }
    }
}
