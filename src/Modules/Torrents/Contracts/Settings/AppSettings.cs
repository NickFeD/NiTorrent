using NiTorrent.Application.Settings.Enums;

namespace NiTorrent.Application.Settings;

public sealed record AppSettings
{
    public MonoTorrentSettings MonoTorrent { get; set; } = new();
    public LibtorrentSettings Libtorrent { get; set; } = new();
    public AppCloseBehavior CloseBehavior { get; set; } = AppCloseBehavior.AskUser;

    public AppSettings Copy() => this with { MonoTorrent = MonoTorrent with { }, Libtorrent = Libtorrent with { } };

    public TorrentEngineSettings GetProfile(EngineProfile profile) => profile switch
    {
        EngineProfile.MonoTorrent => MonoTorrent,
        EngineProfile.Libtorrent => Libtorrent,
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };
}
