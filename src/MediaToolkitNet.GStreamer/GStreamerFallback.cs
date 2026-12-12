#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.GStreamer.Native;

namespace MediaToolkitNet.GStreamer;

/// <summary>
/// Switches an <c>input-selector</c> to a fallback input while the main one delivers nothing, and back when it does.
/// </summary>
/// <remarks>
/// Only silence is noticed: a main source that fails or ends still fails or ends the pipeline. A paused pipeline is silent
/// too, and goes back to the main input with its first buffer. Dispose it before the pipeline.
/// </remarks>
[SupportedOSPlatform("linux")]
public sealed class GStreamerFallback : IDisposable
{
    private readonly Lock _gate = new();
    private readonly GStreamerElement _selector;
    private readonly string _main;
    private readonly string _fallback;
    private readonly long _timeout;
    private readonly GStreamerProbe _watch;
    private readonly Timer _timer;
    private long _last = Environment.TickCount64;
    private bool _onFallback;
    private bool _disposed;

    /// <summary>Selects the main input and starts watching it.</summary>
    /// <param name="selector">The <c>input-selector</c>.</param>
    /// <param name="main">The name of the main input pad, such as <c>sink_0</c>.</param>
    /// <param name="fallback">The name of the input pad to use while the main one is silent.</param>
    /// <param name="timeout">How long a silence it takes.</param>
    /// <exception cref="MediaToolkitNetException">The element has no such pad.</exception>
    public GStreamerFallback(GStreamerElement selector, string main, string fallback, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ArgumentException.ThrowIfNullOrEmpty(main);
        ArgumentException.ThrowIfNullOrEmpty(fallback);
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.FromMilliseconds(1));
        _selector = selector;
        _main = main;
        _fallback = fallback;
        _timeout = (long)timeout.TotalMilliseconds;

        // Selecting the fallback first finds a wrong name now rather than at the first silence.
        selector.SetActivePad(fallback);
        selector.SetActivePad(main);
        _watch = selector.AddProbe(main, GstPadProbeType.Buffer, _ =>
        {
            lock (_gate)
            {
                _last = Environment.TickCount64;
                if (_onFallback && !_disposed)
                {
                    Select(false);
                }
            }

            return GstPadProbeReturn.Ok;
        });

        var period = TimeSpan.FromMilliseconds(Math.Max(1, _timeout / 4));
        _timer = new Timer(_ => Check(), null, period, period);
    }

    /// <summary>True while the fallback input is the one passed on.</summary>
    public bool IsOnFallback
    {
        get
        {
            lock (_gate)
            {
                return _onFallback;
            }
        }
    }

    /// <summary>Stops watching; the input selected stays selected.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
        }

        _timer.Dispose();
        _watch.Dispose();
    }

    private void Check()
    {
        lock (_gate)
        {
            if (_disposed || _onFallback || Environment.TickCount64 - _last < _timeout)
            {
                return;
            }

            try
            {
                Select(true);
            }
            catch (Exception ex) when (ex is ObjectDisposedException or MediaToolkitNetException)
            {
                // The pipeline went away first; nothing may throw out of a timer.
                _disposed = true;
            }
        }
    }

    private void Select(bool fallback)
    {
        _selector.SetActivePad(fallback ? _fallback : _main);
        _onFallback = fallback;
    }
}
