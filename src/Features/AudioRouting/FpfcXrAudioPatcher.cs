using System.Reflection;
using AudioOutputSwitcher.Configuration;
using HarmonyLib;
using UnityEngine.XR.Management;
using IPALogger = IPA.Logging.Logger;

namespace AudioOutputSwitcher.Features.AudioRouting;

/// <summary>
/// In FPFC mode, UnityOpenXR connects to the Oculus OpenXR runtime (OVRServer_x64),
/// reads XR_OCULUS_audio_device_guid, and forces Unity/FMOD audio onto the headset,
/// bypassing Windows per-app audio routing.
/// </summary>
internal sealed class FpfcXrAudioPatcher(IPALogger log, AudioOutputSwitcherConfig config)
{
    private static FpfcXrAudioPatcher? _active;
    private Harmony? _harmony;

    private bool ShouldBlockXr =>
        AudioRoutingService.DetectFpfcFromArgs() &&
        config.Enabled &&
        config.DisableOpenXrInFpfc;

    public void Install()
    {
        if (_harmony is not null)
            return;

        _active = this;
        try
        {
            _harmony = new Harmony("vortex.AudioOutputSwitcher.fpfcxr");
            var prefix = new HarmonyMethod(typeof(FpfcXrAudioPatcher), nameof(BlockXrPrefix));

            void TryPatch(Type type, string methodName)
            {
                if (AccessTools.Method(type, methodName) is { } method)
                    _harmony.Patch(method, prefix: prefix);
            }

            TryPatch(typeof(XRGeneralSettings), "AttemptInitializeXRSDKOnLoad");
            TryPatch(typeof(XRGeneralSettings), "AttemptStartXRSDKOnBeforeSplashScreen");
            TryPatch(typeof(XRGeneralSettings), "InitXRSDK");
            TryPatch(typeof(XRGeneralSettings), "StartXRSDK");
            TryPatch(typeof(XRManagerSettings), "InitializeLoaderSync");

            log.Info("FPFC anti-Oculus OpenXR audio patches installed.");
        }
        catch (Exception ex)
        {
            log.Warn($"Failed to install FPFC XR audio patches: {ex.Message}");
        }
    }

    public void Uninstall()
    {
        try
        {
            _harmony?.UnpatchSelf();
        }
        catch
        {
        }
        finally
        {
            _harmony = null;
            if (ReferenceEquals(_active, this))
                _active = null;
        }
    }

    public bool DeinitializeXrIfLoaded() => DeinitializeXrIfLoaded(ShouldBlockXr, log);

    internal static bool DeinitializeXrIfLoaded(bool shouldBlock, IPALogger? logger = null)
    {
        if (!shouldBlock)
            return false;

        try
        {
            var mgr = XRGeneralSettings.Instance?.Manager;
            if (mgr?.activeLoader is null)
                return false;

            string loaderName = mgr.activeLoader.name;
            logger?.Info($"FPFC mode: deinitializing active XR loader '{loaderName}' to preserve Windows audio routing...");

            try
            {
                mgr.StopSubsystems();
            }
            catch (Exception ex)
            {
                logger?.Debug($"StopSubsystems warning: {ex.Message}");
            }

            mgr.DeinitializeLoader();
            logger?.Info($"FPFC mode: XR loader '{loaderName}' deinitialized.");
            return true;
        }
        catch (Exception ex)
        {
            logger?.Warn($"DeinitializeXrIfLoaded warning: {ex.Message}");
            return false;
        }
    }

    private static bool BlockXrPrefix(MethodBase __originalMethod)
    {
        if (_active is not { ShouldBlockXr: true })
            return true;

        _active._logDebug(__originalMethod);
        return false;
    }

    private void _logDebug(MethodBase method) =>
        log.Debug($"FPFC mode: skipped {method.DeclaringType?.Name}.{method.Name} to keep Windows audio routing.");
}
