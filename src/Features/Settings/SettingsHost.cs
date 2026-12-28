using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioOutputSwitcher.Configuration;
using AudioOutputSwitcher.Features.AudioRouting;
using BeatSaberMarkupLanguage.Attributes;
using BeatSaberMarkupLanguage.Settings;
using SiraUtil.Logging;
using Zenject;

namespace AudioOutputSwitcher.Features.Settings;

internal sealed class SettingsHost : INotifyPropertyChanged, IInitializable, IDisposable
{
    public event PropertyChangedEventHandler? PropertyChanged;

    private const string ResourcePath = "AudioOutputSwitcher.Features.Settings.Settings.bsml";

    private readonly BSMLSettings _bsmlSettings;
    private readonly AudioOutputSwitcherConfig _config;
    private readonly AudioRoutingService _routingService;
    private readonly SiraLog _log;

    private List<object> _deviceOptions = [AudioOutputSwitcherConfig.WindowsDefaultOption];
    private string _statusText;
    private bool _registered;

    public SettingsHost(
        BSMLSettings bsmlSettings,
        AudioOutputSwitcherConfig config,
        AudioRoutingService routingService,
        SiraLog log)
    {
        _bsmlSettings = bsmlSettings;
        _config = config;
        _routingService = routingService;
        _log = log;

        RefreshDeviceList(notify: false);
        _statusText = _routingService.LastStatusMessage;
    }

    public void Initialize()
    {
        try
        {
            _bsmlSettings.AddSettingsMenu("Audio Output Switcher", ResourcePath, this);
            _registered = true;
            _log.Info("Registered BSML settings menu: Audio Output Switcher");
        }
        catch (Exception ex)
        {
            _log.Error($"Failed to register BSML settings menu: {ex}");
        }

        StatusText = _routingService.LastStatusMessage;
    }

    public void Dispose()
    {
        if (!_registered)
            return;

        try
        {
            _bsmlSettings.RemoveSettingsMenu(this);
        }
        catch
        {
        }
        finally
        {
            _registered = false;
        }
    }

    [UIValue("mode-label")]
    public string ModeLabel => _routingService.IsFpfcMode
        ? "Mode de démarrage détecté : FPFC (Desktop)"
        : "Mode de démarrage détecté : VR";

    [UIValue("enabled")]
    public bool Enabled
    {
        get => _config.Enabled;
        set
        {
            _config.Enabled = value;
            _config.Changed();
            Notify();
            if (value)
                ApplyNow();
        }
    }

    [UIValue("fpfc-device")]
    public string FpfcDevice
    {
        get => EnsureOptionExists(_config.FpfcDeviceName);
        set
        {
            _config.FpfcDeviceName = value;
            _config.Changed();
            Notify();
            if (_routingService.IsFpfcMode && _config.Enabled)
                ApplyNow();
        }
    }

    [UIValue("vr-device")]
    public string VrDevice
    {
        get => EnsureOptionExists(_config.VrDeviceName);
        set
        {
            _config.VrDeviceName = value;
            _config.Changed();
            Notify();
            if (!_routingService.IsFpfcMode && _config.Enabled)
                ApplyNow();
        }
    }

    [UIValue("reset-audio")]
    public bool ResetUnityAudio
    {
        get => _config.ResetUnityAudioOnSwitch;
        set
        {
            _config.ResetUnityAudioOnSwitch = value;
            _config.Changed();
            Notify();
        }
    }

    [UIValue("disable-xr-fpfc")]
    public bool DisableOpenXrInFpfc
    {
        get => _config.DisableOpenXrInFpfc;
        set
        {
            _config.DisableOpenXrInFpfc = value;
            _config.Changed();
            Notify();
            if (value && _routingService.IsFpfcMode && _config.Enabled)
                ApplyNow();
        }
    }

    [UIValue("device-options")]
    public List<object> DeviceOptions => _deviceOptions;

    [UIValue("status-text")]
    public string StatusText
    {
        get => _statusText;
        private set
        {
            _statusText = value;
            Notify();
        }
    }

    [UIAction("apply-now")]
    public void ApplyNow()
    {
        _routingService.ApplyForCurrentMode(allowUnityReset: _config.ResetUnityAudioOnSwitch);
        StatusText = _routingService.LastStatusMessage;
    }

    [UIAction("refresh-devices")]
    public void RefreshDevices()
    {
        RefreshDeviceList(notify: true);
        StatusText = $"{_deviceOptions.Count - 1} périphérique(s) audio actif(s) détecté(s).";
    }

    private void RefreshDeviceList(bool notify)
    {
        List<object> list = [AudioOutputSwitcherConfig.WindowsDefaultOption];
        try
        {
            foreach (var device in _routingService.GetActivePlaybackDevices())
            {
                if (!list.Contains(device.FriendlyName))
                    list.Add(device.FriendlyName);
            }
        }
        catch (Exception ex)
        {
            _log.Error($"RefreshDeviceList error: {ex}");
        }

        if (!string.IsNullOrWhiteSpace(_config.FpfcDeviceName) && !list.Contains(_config.FpfcDeviceName))
            list.Add(_config.FpfcDeviceName);
        if (!string.IsNullOrWhiteSpace(_config.VrDeviceName) && !list.Contains(_config.VrDeviceName))
            list.Add(_config.VrDeviceName);

        _deviceOptions = list;
        if (notify)
        {
            Notify(nameof(DeviceOptions));
            Notify(nameof(FpfcDevice));
            Notify(nameof(VrDevice));
        }
    }

    private string EnsureOptionExists(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return AudioOutputSwitcherConfig.WindowsDefaultOption;
        if (!_deviceOptions.Contains(name))
            _deviceOptions.Add(name);
        return name;
    }

    private void Notify([CallerMemberName] string? prop = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(prop));
}
