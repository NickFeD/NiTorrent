using NiTorrent.Application.Settings;
using NiTorrent.Application.Settings.Enums;
using Nucs.JsonSettings;

namespace NiTorrent.Infrastructure.Settings;

public class AppJsonSettings : JsonSettings
{
    public override string FileName { get; set; } = null!;

    public AppJsonSettings()
        : base()
    {
    }

    public AppJsonSettings(string fileName) : base(fileName)
    {
    }

    public MonoTorrentSettings? MonoTorrent { get; set; }
    public LibtorrentSettings? Libtorrent { get; set; }
    public MonoTorrentSettings? EngineSettings { get; set; }
    public bool ShouldSerializeEngineSettings() => false;
    public AppCloseBehavior CloseBehavior { get; set; } = AppCloseBehavior.AskUser;
}
