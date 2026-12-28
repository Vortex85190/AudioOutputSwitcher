using AudioOutputSwitcher.Configuration;
using Zenject;

namespace AudioOutputSwitcher.Features.AudioRouting;

internal sealed class AudioRoutingInstaller(AudioOutputSwitcherConfig config) : Installer
{
    public override void InstallBindings()
    {
        Container.BindInstance(config).AsSingle();
        Container.Bind<WindowsAudioRouter>().AsSingle();
        Container.BindInterfacesAndSelfTo<AudioRoutingService>().AsSingle();
    }
}
