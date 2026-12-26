using NiTorrent.Application.Abstractions;

namespace NiTorrent.Presentation.Features.Settings;

public sealed class AboutUsSettingViewModel(IAppInfo appInfo)
{
    public string Product => $"NiTorrent {appInfo.VersionWithPrefix}";
}
