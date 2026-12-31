#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Diagnostics;
using System.Runtime.InteropServices;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Interop;
using MediaToolkitNet.Interop.Com;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>A text track of the media open in a <see cref="MediaFoundationPlayer"/>.</summary>
/// <param name="Label">The name the track was given, or <see langword="null"/>.</param>
/// <param name="Language">The language it is in, or <see langword="null"/> when none is named.</param>
/// <param name="Embedded">True when the track is in the media itself, false when it was added from a file.</param>
public sealed record MediaFoundationSubtitleTrack(string? Label, string? Language, bool Embedded);

/// <summary>A piece of subtitle text and when it is on the screen.</summary>
/// <param name="Start">When it appears.</param>
/// <param name="Duration">How long it stays.</param>
/// <param name="Text">The text, its lines separated by <c>\n</c>.</param>
public sealed record MediaFoundationSubtitle(TimeSpan Start, TimeSpan Duration, string Text);

public sealed unsafe partial class MediaFoundationPlayer
{
    // MF_TIMED_TEXT_CUE_EVENT, MF_TIMED_TEXT_TRACK_READY_STATE and MF_TIMED_TEXT_TRACK_KIND.
    private const int CueActive = 0;
    private const int CueInactive = 1;
    private const int TrackLoaded = 2;
    private const int TrackError = 3;
    private const int KindSubtitles = 1;

    // MF_MEDIA_ENGINE_TIMEDTEXT.
    private static readonly Guid TimedTextService = new("805ea411-92e0-4e59-9b6e-5c7d7915e64f");

    // The cues on the screen now, by cue id.
    private readonly Dictionary<uint, MediaFoundationSubtitle> _showing = [];

    private ComRef<IMFTimedText> _text;
    private void* _textNotify;
    private bool _subtitleHandlerThrew;

    // The text the window should show now, and whether it has changed since the window was drawn.
    private volatile string _shown = string.Empty;
    private volatile bool _redraw;

    /// <summary>The text tracks of the open media: its own, then those added. Empty when nothing is open.</summary>
    public IReadOnlyList<MediaFoundationSubtitleTrack> SubtitleTracks
    {
        get
        {
            var tracks = new List<MediaFoundationSubtitleTrack>();
            ForEachTrack(track => tracks.Add(new MediaFoundationSubtitleTrack(
                Text(track, static (t, p) => t.GetLabel(p)),
                Text(track, static (t, p) => t.GetLanguage(p)),
                track.IsInBand() != 0)));
            return tracks;
        }
    }

    /// <summary>The position in <see cref="SubtitleTracks"/> of the track that is shown, or -1 for none.</summary>
    /// <remarks>The choice is the open media's: <see cref="Open"/> starts with the one Windows takes, mostly none.</remarks>
    public int SubtitleTrack
    {
        get
        {
            var chosen = -1;
            var index = 0;
            ForEachTrack(track =>
            {
                if (track.IsActive() != 0)
                {
                    chosen = index;
                }

                index++;
            });
            return chosen;
        }

        set
        {
            Require();
            var ids = new List<uint>();
            ForEachTrack(track => ids.Add(track.GetId()));
            ArgumentOutOfRangeException.ThrowIfLessThan(value, -1);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(value, ids.Count);
            for (var i = 0; i < ids.Count; i++)
            {
                HResult.ThrowIfFailed(_text.Value.SelectTrack(ids[i], i == value ? 1 : 0), "IMFTimedText::SelectTrack");
            }

            bool cleared;
            lock (_gate)
            {
                cleared = _showing.Count > 0;
                _showing.Clear();
                Show([]);
            }

            if (cleared)
            {
                RaiseSubtitles([]);
            }
        }
    }

    /// <summary>
    /// What should be on the screen now changed: the texts of the chosen track that are due, none when the screen is to be
    /// cleared. Raised on a Media Foundation thread. A handler that throws is reported to <see cref="Failed"/> and gets no
    /// more until the media is opened again.
    /// </summary>
    public event EventHandler<IReadOnlyList<MediaFoundationSubtitle>>? SubtitlesChanged;

    /// <summary>
    /// Adds a subtitle file (SubRip, WebVTT or TTML) to the open media, without choosing it, and gives its position in
    /// <see cref="SubtitleTracks"/>.
    /// </summary>
    /// <param name="uri">A path or an address.</param>
    /// <param name="language">The language to list the track with.</param>
    /// <param name="label">The name to list the track with.</param>
    /// <exception cref="MediaToolkitNetException">The file is not there or Windows cannot read it as subtitles.</exception>
    public int AddSubtitles(string uri, string? language = null, string? label = null)
    {
        Require();
        ArgumentException.ThrowIfNullOrWhiteSpace(uri);
        var isAddress = uri.Contains("://", StringComparison.Ordinal);
        var location = isAddress ? uri : Path.GetFullPath(uri);
        if (!isAddress && !File.Exists(location))
        {
            throw new MediaToolkitNetException(BackendName, $"could not add subtitles from {uri}: there is no such file", 0);
        }

        var before = new HashSet<uint>();
        ForEachTrack(track => before.Add(track.GetId()));

        uint id;
        HResult.ThrowIfFailed(
            _text.Value.AddDataSourceFromUrl(location, label, language, KindSubtitles, 0, &id),
            $"IMFTimedText::AddDataSourceFromUrl ({uri})");

        // The file is read on another thread.
        var added = id;
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var state = 0;
            var index = 0;
            var found = -1;
            ForEachTrack(track =>
            {
                if (track.GetId() == added)
                {
                    found = index;
                    state = track.GetReadyState();
                }

                index++;
            });

            if (state == TrackLoaded)
            {
                // TTML gives the text to further tracks, one for each language in the file, and leaves the one added empty.
                return WithText(before) ?? found;
            }

            if (state == TrackError || waited.Elapsed > OpenTimeout)
            {
                throw new MediaToolkitNetException(BackendName, $"could not add subtitles from {uri}: Windows could not read them", 0);
            }

            Thread.Sleep(10);
        }
    }

    private int? WithText(HashSet<uint> before)
    {
        int? found = null;
        var index = 0;
        ForEachTrack(track =>
        {
            void* pointer;
            if (found is null && !before.Contains(track.GetId()) && HResult.Succeeded(track.GetCueList(&pointer)))
            {
                using var cues = ComRef<IMFTimedTextCueList>.Adopt(pointer);
                if (cues.Value.GetLength() > 0)
                {
                    found = index;
                }
            }

            index++;
        });
        return found;
    }

    private void OpenTimedText()
    {
        _subtitleHandlerThrew = false;

        using var services = ComRef<IMFGetService>.Borrow(_engine.Pointer);
        var service = TimedTextService;
        var iid = typeof(IMFTimedText).GUID;
        void* text;
        HResult.ThrowIfFailed(services.Value.GetService(&service, &iid, &text), "IMFGetService::GetService(timed text)");
        _text = ComRef<IMFTimedText>.Adopt(text);

        // Held until the engine is gone, as the engine's own callback is.
        _textNotify = TimedTextNotify.CreatePointer(OnCue);
        HResult.ThrowIfFailed(_text.Value.RegisterNotifications(_textNotify), "IMFTimedText::RegisterNotifications");
    }

    private void CloseTimedText()
    {
        _text.Dispose();
        _text = default;
        lock (_gate)
        {
            _showing.Clear();
            Show([]);
        }
    }

    // Called with the gate held.
    private void Show(MediaFoundationSubtitle[] showing)
    {
        _shown = string.Join('\n', showing.Select(s => s.Text));
        _redraw = true;
    }

    private void ReleaseTimedTextNotify()
    {
        if (_textNotify is not null)
        {
            Com.Release(_textNotify);
            _textNotify = null;
        }
    }

    // On a Media Foundation thread.
    private void OnCue(int cueEvent, void* pointer)
    {
        MediaFoundationSubtitle[] showing;
        lock (_gate)
        {
            if (cueEvent is CueActive or CueInactive && pointer is not null)
            {
                using var cue = ComRef<IMFTimedTextCue>.Borrow(pointer);
                var id = cue.Value.GetId();
                if (cueEvent == CueActive)
                {
                    _showing[id] = new MediaFoundationSubtitle(
                        Seconds(cue.Value.GetStartTime()), Seconds(cue.Value.GetDuration()), Lines(cue.Value));
                }
                else if (!_showing.Remove(id))
                {
                    return;
                }
            }
            else if (_showing.Count > 0)
            {
                _showing.Clear();
            }
            else
            {
                return;
            }

            showing = [.. _showing.Values.OrderBy(s => s.Start)];
            Show(showing);
        }

        RaiseSubtitles(showing);
    }

    private void RaiseSubtitles(IReadOnlyList<MediaFoundationSubtitle> showing)
    {
        if (SubtitlesChanged is not { } handler || _disposed || _subtitleHandlerThrew)
        {
            return;
        }

        var outer = _inCallback;
        _inCallback = true;
        try
        {
            handler(this, showing);
        }
        catch (Exception ex)
        {
            _subtitleHandlerThrew = true;
            SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(BackendName, $"a SubtitlesChanged handler threw: {ex.Message}", 0));
        }
        finally
        {
            _inCallback = outer;
        }
    }

    private void ForEachTrack(Action<IMFTimedTextTrack> visit)
    {
        if (_text.IsNull)
        {
            return;
        }

        void* list;
        HResult.ThrowIfFailed(_text.Value.GetTextTracks(&list), "IMFTimedText::GetTextTracks");
        using var tracks = ComRef<IMFTimedTextTrackList>.Adopt(list);
        var count = tracks.Value.GetLength();
        for (uint i = 0; i < count; i++)
        {
            void* pointer;
            HResult.ThrowIfFailed(tracks.Value.GetTrack(i, &pointer), "IMFTimedTextTrackList::GetTrack");
            using var track = ComRef<IMFTimedTextTrack>.Adopt(pointer);
            visit(track.Value);
        }
    }

    private delegate int ReadText(IMFTimedTextTrack track, char** text);

    private static string? Text(IMFTimedTextTrack track, ReadText read)
    {
        char* text = null;
        if (HResult.Failed(read(track, &text)) || text is null)
        {
            return null;
        }

        var value = new string(text);
        Ole32.CoTaskMemFree(text);
        return value.Length == 0 ? null : value;
    }

    private static string Lines(IMFTimedTextCue cue)
    {
        var lines = new List<string>();
        var count = cue.GetLineCount();
        for (uint i = 0; i < count; i++)
        {
            void* pointer;
            if (HResult.Failed(cue.GetLine(i, &pointer)))
            {
                continue;
            }

            using var line = ComRef<IMFTimedTextFormattedText>.Adopt(pointer);
            char* text = null;
            if (HResult.Succeeded(line.Value.GetText(&text)) && text is not null)
            {
                lines.Add(new string(text));
                Ole32.CoTaskMemFree(text);
            }
        }

        return string.Join('\n', lines);
    }
}
