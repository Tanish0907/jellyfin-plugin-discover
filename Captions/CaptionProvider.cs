using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Controller.Subtitles;
using MediaBrowser.Model.Providers;

namespace Jellyfin.Plugin.Captions;

/// <summary>Lets Jellyfin itself use the source, in "Edit subtitles" and in its "Download missing subtitles" task.</summary>
public class CaptionProvider(CaptionSource source, ILibraryManager library) : ISubtitleProvider
{
    public string Name => "Captions";

    public IEnumerable<VideoContentType> SupportedMediaTypes => [VideoContentType.Movie, VideoContentType.Episode];

    public async Task<IEnumerable<RemoteSubtitleInfo>> Search(SubtitleSearchRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.MediaPath) || library.FindByPath(request.MediaPath, false) is not Video video) return [];
        var found = await source.Search(video, request.Language, cancellationToken).ConfigureAwait(false);
        return found.Where(c => !request.IsPerfectMatch || c.Exact).Select(c => new RemoteSubtitleInfo
        {
            Id = $"{c.Id}-{c.Language}-{(c.Forced ? 1 : 0)}{(c.HearingImpaired ? 1 : 0)}",
            Name = c.Name, ProviderName = Name, Format = c.Format, ThreeLetterISOLanguageName = c.Language,
            IsHashMatch = c.Exact, Forced = c.Forced, HearingImpaired = c.HearingImpaired, FrameRate = c.FrameRate
        });
    }

    public Task<SubtitleResponse> GetSubtitles(string id, CancellationToken cancellationToken)
    {
        var p = id.Split('-');
        if (p.Length != 3 || p[2].Length != 2) throw new ArgumentException("Unknown captions.", nameof(id));
        return source.Download(p[0], p[1], p[2][0] == '1', p[2][1] == '1', cancellationToken);
    }
}
