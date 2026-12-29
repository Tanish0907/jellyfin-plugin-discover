using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Channels;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Enums;

namespace Jellyfin.Plugin.Discover.Services;

/// <summary>Offers running streams to Jellyfin as a channel, so its normal player and apps can play them.</summary>
public class StreamChannel(Streamer streamer, TorrentEngine engine, IUserManager users) : IChannel, IHasCacheKey
{
    public const string ChannelName = "Discover streams";

    public string Name => ChannelName;
    public string Description => "Downloads that can be watched while they finish.";
    public string DataVersion => "1";
    public string HomePageUrl => string.Empty;
    public ChannelParentalRating ParentalRating => ChannelParentalRating.GeneralAudience;

    public InternalChannelFeatures GetChannelFeatures() => new() { MediaTypes = [ChannelMediaType.Video], ContentTypes = [ChannelMediaContentType.Clip] };

    /// <summary>Administrators only, like the rest of Discover.</summary>
    public bool IsEnabledFor(string userId) => Allowed(userId);

    private bool Allowed(string? userId) => Guid.TryParse(userId, out var id) && (id == Guid.Empty || users.GetUserById(id)?.HasPermission(PermissionKind.IsAdministrator) == true);

    public string GetCacheKey(string? userId) => $"{Allowed(userId)}-{streamer.Version}-{engine.Version}";

    public Task<ChannelItemResult> GetChannelItems(InternalChannelItemQuery query, CancellationToken cancellationToken)
    {
        if (!Allowed(query.UserId.ToString())) return Task.FromResult(new ChannelItemResult { Items = [], TotalRecordCount = 0 });
        var all = streamer.Playable().Select(x => (x.File.Key, x.File.Ready, File: x.File.File.Name, Source: x.File.Source!, x.Item))
            .Concat(engine.Playable().Select(x => (x.File.Key, x.File.Ready, File: x.File.File.Path, Source: x.File.Source!, x.Item)));
        var items = all.Select(x => new ChannelItemInfo
        {
            // A newer date tells Jellyfin to replace the details it saved, such as the address from before a restart.
            Id = x.Key, DateModified = x.Ready, Type = ChannelItemType.Media, MediaType = ChannelMediaType.Video, ContentType = ChannelMediaContentType.Clip,
            Name = x.Item.Kind == Kinds.Series ? $"{x.Item.Title} · {Path.GetFileNameWithoutExtension(x.File)}" : x.Item.Title,
            ImageUrl = x.Item.Poster, ProductionYear = x.Item.Year, DateCreated = x.Item.Added, RunTimeTicks = x.Source.RunTimeTicks, MediaSources = [x.Source]
        }).ToList();
        return Task.FromResult(new ChannelItemResult { Items = items, TotalRecordCount = items.Count });
    }

    public Task<DynamicImageResponse> GetChannelImage(ImageType type, CancellationToken cancellationToken) => Task.FromResult(new DynamicImageResponse { HasImage = false });

    public IEnumerable<ImageType> GetSupportedChannelImages() => [];
}
