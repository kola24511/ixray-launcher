using System.Text.RegularExpressions;
using IXRay.Launcher.Core.Launching;
using IXRay.Launcher.Core.Localization;
using static IXRay.Launcher.Core.Localization.LocalizedText;

namespace IXRay.Launcher.Core.Packages;

internal sealed class GitTransferProgress(string packageName, TimeProvider? timeProvider = null)
{
    private static readonly Regex Percentage = new(@"^\s*([0-9]{1,3})%", RegexOptions.CultureInvariant);
    private static readonly Regex ObjectCount = new(@"^[0-9]{1,3}%\s+\(([0-9]+)/[0-9]+\)", RegexOptions.CultureInvariant);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;
    private (long Timestamp, long Count)? compressionSample;
    private double? compressionRate;

    public LaunchProgress? Parse(string line)
    {
        var message = line.Replace("\u001b[K", "", StringComparison.Ordinal).Trim();
        if (message.StartsWith("remote:", StringComparison.Ordinal))
            message = message["remote:".Length..].TrimStart();

        var separator = message.IndexOf(':');
        if (separator < 0) return null;
        var title = message[..separator];
        var (phase, measurable) = title switch
        {
            "Enumerating objects" => (L("PreparingGitObjectsOnTheServer"), false),
            "Counting objects" => (L("CountingGitObjectsOnTheServer"), false),
            "Compressing objects" => (L("CompressingGitObjects"), false),
            "Receiving objects" => (L("ReceivingGitObjects"), true),
            "Resolving deltas" => (L("ResolvingGitDeltas"), true),
            "Unpacking objects" => (L("UnpackingGitObjects"), true),
            _ => ("", false)
        };
        if (!phase.HasText) return null;

        var detail = message[(separator + 1)..].Trim();
        const string completed = ", done.";
        if (detail.EndsWith(completed, StringComparison.Ordinal)) detail = detail[..^completed.Length];
        var percent = GetPercent(detail, measurable);
        if (title == "Receiving objects")
            detail = detail.Replace(" | ", " · ", StringComparison.Ordinal);

        LocalizedText detailText = detail;
        if (title == "Compressing objects" && GetCompressionRate(detail) is { } rate)
            detailText += L("GitObjectsPerSecond", rate);

        var status = phase + " · " + packageName;
        return new(detailText.HasText ? Compose($"{status} · {detailText}") : status, percent);
    }

    private double? GetCompressionRate(string detail)
    {
        var countMatch = ObjectCount.Match(detail);
        if (!long.TryParse(countMatch.Groups[1].Value, out var count)) return null;

        var now = clock.GetTimestamp();
        if (compressionSample is not { } previous || count < previous.Count)
        {
            compressionSample = (now, count);
            compressionRate = null;
        }
        else
        {
            var seconds = clock.GetElapsedTime(previous.Timestamp, now).TotalSeconds;
            if (seconds >= 1)
            {
                compressionSample = (now, count);
                compressionRate = (count - previous.Count) / seconds;
            }
        }
        return compressionRate;
    }

    private static double? GetPercent(string detail, bool measurable)
    {
        if (!measurable) return null;
        var match = Percentage.Match(detail);
        return int.TryParse(match.Groups[1].Value, out var percent) && percent <= 100 ? percent : null;
    }
}
