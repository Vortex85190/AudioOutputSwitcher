namespace AudioOutputSwitcher.Features.AudioRouting;

internal sealed record AudioDeviceInfo(string Id, string FriendlyName, bool IsSystemDefault);
