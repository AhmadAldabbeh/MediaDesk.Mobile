using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MediaDesk.Core;

internal static partial class HtmlVideoSource
{
    internal static Uri? InstagramCanonicalPost(Uri page, string html)
    {
        foreach (Match tag in CanonicalTag().Matches(NonMarkup().Replace(html, "")))
        {
            var attributes = Attribute().Matches(tag.Value)
                .ToLookup(match => match.Groups["name"].Value, match => match.Groups["value"].Value,
                    StringComparer.OrdinalIgnoreCase);
            string? value = null;
            if (attributes["rel"].Any(rel => rel.Equals("canonical", StringComparison.OrdinalIgnoreCase)))
                value = attributes["href"].FirstOrDefault();
            else if (attributes["property"].Any(property => property.Equals("og:url", StringComparison.OrdinalIgnoreCase)))
                value = attributes["content"].FirstOrDefault();
            if (value is not null && Resolve(page, value) is { } uri &&
                PlatformVideoDownloader.GetPlatform(uri) == "Instagram" &&
                uri.AbsolutePath.Trim('/').Split('/') is [("p" or "reel" or "reels" or "tv"), _])
                return uri;
        }
        return null;
    }

    [GeneratedRegex(@"<(?:link|meta)(?=\s)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex CanonicalTag();

    internal static Uri? Find(Uri page, string html)
        => FindCandidates(page, html).FirstOrDefault();

    internal static IEnumerable<Uri> FindCandidates(Uri page, string html)
    {
        string original = html;
        html = NonMarkup().Replace(html, "");
        foreach (Match video in VideoOpening().Matches(html))
        {
            if (Source(page, video.Value) is { } direct)
                yield return direct;

            int start = video.Index + video.Length;
            int end = html.IndexOf("</video", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0)
                continue;

            foreach (Match source in SourceTag().Matches(html[start..end]))
            {
                if (Source(page, source.Value) is { } candidate)
                    yield return candidate;
            }
        }

        foreach (Match tag in AudioOpening().Matches(html))
            if (Source(page, tag.Value) is { } audio)
                yield return audio;

        foreach (Match tag in MetaTag().Matches(html))
        {
            var attributes = Attribute().Matches(tag.Value)
                .ToLookup(match => match.Groups["name"].Value, match => match.Groups["value"].Value,
                    StringComparer.OrdinalIgnoreCase);
            var property = attributes["property"].Concat(attributes["name"]).FirstOrDefault()?.ToLowerInvariant();
            if (property is "og:video" or "og:video:url" or "og:video:secure_url" or
                "og:audio" or "og:audio:url" or "og:audio:secure_url")
                if (attributes["content"].FirstOrDefault() is { } content && Resolve(page, content) is { } media)
                    yield return media;
        }

        foreach (string payload in SocialPayloads(page, original))
            foreach (var media in ReadJsonMedia(page, payload))
                yield return media;

        foreach (Match match in MediaLink().Matches(html))
            if (Resolve(page, match.Groups["url"].Value) is { } media)
                yield return media;
    }

    private static IEnumerable<string> SocialPayloads(Uri page, string html)
    {
        yield return html;
        if (PlatformVideoDownloader.GetPlatform(page) is not ("Instagram" or "Facebook")) yield break;

        string decoded = WebUtility.HtmlDecode(html);
        if (decoded != html) yield return decoded;
        if (decoded.Contains("\\\"", StringComparison.Ordinal))
            yield return decoded.Replace("\\\"", "\"").Replace("\\\\", "\\");
    }

    private static IEnumerable<Uri> ReadJsonMedia(Uri page, string payload)
    {
        foreach (Match match in PublicMediaJson().Matches(payload))
        {
            string? value;
            try { value = JsonSerializer.Deserialize<string>(match.Groups["url"].Value); }
            catch (JsonException) { continue; }
            if (value is not null && Resolve(page, value) is { } media)
                yield return media;
        }

        if (PlatformVideoDownloader.GetPlatform(page) != "Instagram") yield break;
        foreach (Match match in InstagramVideoVersions().Matches(payload))
        {
            JsonDocument versions;
            try { versions = JsonDocument.Parse(match.Groups["array"].Value); }
            catch (JsonException) { continue; }
            using (versions)
            {
                var candidates = new List<(Uri Uri, int Width)>();
                foreach (var entry in versions.RootElement.EnumerateArray())
                    if (entry.ValueKind == JsonValueKind.Object &&
                        entry.TryGetProperty("url", out var url) && url.ValueKind == JsonValueKind.String &&
                        url.GetString() is { } value && Resolve(page, value) is { } media)
                    {
                        int width = entry.TryGetProperty("width", out var pixels) &&
                            pixels.ValueKind == JsonValueKind.Number && pixels.TryGetInt32(out int size) ? size : 0;
                        candidates.Add((media, width));
                    }
                foreach (var candidate in candidates.OrderByDescending(item => item.Width))
                    yield return candidate.Uri;
            }
        }
    }

    [GeneratedRegex("""(?<!\\)"video_versions"\s*:\s*(?<array>\[\s*(?:\{[^{}]*\}\s*,?\s*)*\])""", RegexOptions.IgnoreCase, 1000)]
    private static partial Regex InstagramVideoVersions();

    [GeneratedRegex("""<a\b[^>]*\bhref\s*=\s*(?<quote>["'])(?<url>[^"'<>]+\.(?:mp3|m4a|aac|ogg|wav|flac|mp4|webm)(?:\?[^"'<>]*)?)\k<quote>""", RegexOptions.IgnoreCase)]
    private static partial Regex MediaLink();

    private static Uri? Source(Uri page, string tag)
    {
        var match = SourceAttribute().Match(tag);
        if (!match.Success)
            return null;

        var value = match.Groups["quoted"].Success ? match.Groups["quoted"].Value : match.Groups["bare"].Value;
        return Resolve(page, value);
    }

    private static Uri? Resolve(Uri page, string value) =>
        Uri.TryCreate(page, WebUtility.HtmlDecode(value).Trim(), out var uri) &&
               uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 &&
               (page.Scheme != "https" || uri.Scheme == "https") &&
               !uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) &&
               !uri.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)
            ? uri : null;

    [GeneratedRegex(@"<audio(?=\s|>)[^>]*>(?:.*?)</audio\s*>|<audio(?=\s|>)[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex AudioOpening();

    [GeneratedRegex(@"<meta(?=\s)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTag();

    [GeneratedRegex("""(?<name>[\w:-]+)\s*=\s*(?<quote>["'])(?<value>.*?)\k<quote>""", RegexOptions.Singleline)]
    private static partial Regex Attribute();

    [GeneratedRegex("""(?<!\\)"(?:video_url|playable_url_quality_hd|playable_url|browser_native_hd_url|browser_native_sd_url|progressive_url|hd_src(?:_no_ratelimit)?|sd_src(?:_no_ratelimit)?|playAddr|downloadAddr|contentUrl)"\s*:\s*(?<url>"(?:[^"\\]|\\.)*")""", RegexOptions.IgnoreCase)]
    private static partial Regex PublicMediaJson();

    [GeneratedRegex(@"<!--.*?-->|<script\b[^>]*>.*?</script\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex NonMarkup();

    [GeneratedRegex(@"<video(?=\s|>)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex VideoOpening();

    [GeneratedRegex(@"<source(?=\s|/?>)[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex SourceTag();

    [GeneratedRegex(@"\ssrc\s*=\s*(?:(?<quote>[""'])(?<quoted>.*?)\k<quote>|(?<bare>[^\s>""']+))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SourceAttribute();
}

