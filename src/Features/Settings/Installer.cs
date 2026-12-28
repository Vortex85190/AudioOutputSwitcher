using Zenject;

namespace AudioOutputSwitcher.Features.Settings;

internal sealed class SettingsInstaller : Installer
{
    public override void InstallBindings()
    {
        Container.BindInterfacesTo<SettingsHost>().AsSingle();
    }
}
