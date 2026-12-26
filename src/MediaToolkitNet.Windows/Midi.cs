#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Channels;
using MediaToolkitNet.Abstractions;
using MediaToolkitNet.Windows.Native;

namespace MediaToolkitNet.Windows;

/// <summary>A MIDI port, input or output, as WinMM numbers it.</summary>
/// <param name="Index">The number to open it by. Windows renumbers ports when one comes or goes.</param>
/// <param name="Name">What the driver calls it, cut at 31 characters by WinMM.</param>
public sealed record MidiDevice(int Index, string Name);

/// <summary>A channel message of up to three bytes: a status byte and two data bytes of seven bits.</summary>
/// <param name="Status">The status byte, with the channel in its low four bits for a channel message.</param>
/// <param name="Data1">The first data byte, a note or a controller.</param>
/// <param name="Data2">The second data byte, a velocity or a value.</param>
public readonly record struct MidiMessage(byte Status, byte Data1 = 0, byte Data2 = 0)
{
    /// <summary>The status byte without its channel: 0x80 note off, 0x90 note on, 0xB0 control change, 0xC0 program change.</summary>
    public byte Kind => Status < 0xF0 ? (byte)(Status & 0xF0) : Status;

    /// <summary>The channel, 0 to 15, or <see langword="null"/> for a system message.</summary>
    public int? Channel => Status is >= 0x80 and < 0xF0 ? Status & 0x0F : null;

    /// <summary>The message as WinMM packs it: status, then the data bytes, from the lowest byte up.</summary>
    public uint Packed => Status | ((uint)Data1 << 8) | ((uint)Data2 << 16);

    /// <summary>Unpacks a message from WinMM.</summary>
    public static MidiMessage FromPacked(uint packed) => new((byte)packed, (byte)(packed >> 8), (byte)(packed >> 16));

    /// <summary>Starts a note.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The channel is not 0 to 15, or the note or velocity not 0 to 127.</exception>
    public static MidiMessage NoteOn(int channel, int note, int velocity) => Channel3(0x90, channel, note, velocity);

    /// <summary>Ends a note.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The channel is not 0 to 15, or the note or velocity not 0 to 127.</exception>
    public static MidiMessage NoteOff(int channel, int note, int velocity = 0) => Channel3(0x80, channel, note, velocity);

    /// <summary>Sets a controller, such as 7 for volume.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The channel is not 0 to 15, or the controller or value not 0 to 127.</exception>
    public static MidiMessage ControlChange(int channel, int controller, int value) => Channel3(0xB0, channel, controller, value);

    /// <summary>Chooses an instrument.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The channel is not 0 to 15, or the program not 0 to 127.</exception>
    public static MidiMessage ProgramChange(int channel, int program) => Channel3(0xC0, channel, program, 0);

    private static MidiMessage Channel3(int kind, int channel, int first, int second)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(channel);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(channel, 15);
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(first, 127);
        ArgumentOutOfRangeException.ThrowIfNegative(second);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(second, 127);
        return new MidiMessage((byte)(kind | channel), (byte)first, (byte)second);
    }
}

/// <summary>A message that came in, with the time it arrived.</summary>
/// <param name="Message">The message.</param>
/// <param name="Timestamp">The time since <see cref="MidiInput.Start"/>, as the driver stamped it, to a millisecond.</param>
public readonly record struct MidiInputMessage(MidiMessage Message, TimeSpan Timestamp);

/// <summary>An output MIDI port, opened through WinMM.</summary>
/// <remarks>
/// Windows has a synthesiser of its own, "Microsoft GS Wavetable Synth", on every installation. The ports are those of the old
/// WinMM interface: ones made by Windows MIDI Services appear here only as far as it shows them to WinMM.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MidiOutput : IDisposable
{
    private readonly Lock _gate = new();
    private nint _handle;

    /// <summary>Opens a port.</summary>
    /// <param name="device">The port from <see cref="GetDevices"/>, or <see langword="null"/> for the one Windows chose.</param>
    /// <exception cref="MediaToolkitNetException">There is no such port, or another program has it.</exception>
    public MidiOutput(MidiDevice? device = null)
    {
        nint handle;
        var result = WinMm.midiOutOpen(&handle, device is null ? WinMm.Mapper : (uint)device.Index, 0, 0, 0);
        if (result != 0)
        {
            throw WinMm.Error($"midiOutOpen ({device?.Name ?? "the default port"})", result, input: false);
        }

        _handle = handle;
    }

    /// <summary>The output ports.</summary>
    public static IReadOnlyList<MidiDevice> GetDevices()
    {
        var devices = new List<MidiDevice>();
        var caps = stackalloc byte[WinMm.CapsSize];
        for (var i = 0u; i < WinMm.midiOutGetNumDevs(); i++)
        {
            if (WinMm.midiOutGetDevCapsW(i, caps, WinMm.CapsSize) == 0)
            {
                devices.Add(new MidiDevice((int)i, WinMm.NameIn(caps)));
            }
        }

        return devices;
    }

    /// <summary>Sends a message. It returns when the driver has taken it, not when it has sounded.</summary>
    /// <exception cref="ObjectDisposedException">The port is closed.</exception>
    /// <exception cref="MediaToolkitNetException">The driver refused the message.</exception>
    public void Send(MidiMessage message)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            var result = WinMm.midiOutShortMsg(_handle, message.Packed);
            if (result != 0)
            {
                throw WinMm.Error("midiOutShortMsg", result, input: false);
            }
        }
    }

    /// <summary>Sends a system exclusive message and returns when the driver has sent all of it.</summary>
    /// <param name="message">The bytes from <c>F0</c> to <c>F7</c>, both included.</param>
    /// <exception cref="ArgumentException">The message does not start with <c>F0</c> and end with <c>F7</c>.</exception>
    /// <exception cref="MediaToolkitNetException">The driver refused the message or did not finish it in five seconds.</exception>
    public void SendSysEx(ReadOnlySpan<byte> message)
    {
        if (message.Length < 2 || message[0] != 0xF0 || message[^1] != 0xF7)
        {
            throw new ArgumentException("A system exclusive message runs from F0 to F7.", nameof(message));
        }

        // The header and the data are the driver's until it says it is done, so they are native memory freed only then.
        var header = (byte*)NativeMemory.AllocZeroed(WinMm.HeaderSize);
        var data = (byte*)NativeMemory.Alloc((nuint)message.Length);
        message.CopyTo(new Span<byte>(data, message.Length));
        *(byte**)header = data;
        *(uint*)(header + 8) = (uint)message.Length;

        var finished = false;
        try
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_handle == 0, this);
                var result = WinMm.midiOutPrepareHeader(_handle, header, WinMm.HeaderSize);
                if (result != 0)
                {
                    throw WinMm.Error("midiOutPrepareHeader", result, input: false);
                }

                result = WinMm.midiOutLongMsg(_handle, header, WinMm.HeaderSize);
                if (result != 0)
                {
                    WinMm.midiOutUnprepareHeader(_handle, header, WinMm.HeaderSize);
                    finished = true;
                    throw WinMm.Error("midiOutLongMsg", result, input: false);
                }

                finished = SpinWait.SpinUntil(() => (Volatile.Read(ref *(uint*)(header + WinMm.HeaderFlags)) & WinMm.HeaderDone) != 0, TimeSpan.FromSeconds(5));
                if (finished)
                {
                    WinMm.midiOutUnprepareHeader(_handle, header, WinMm.HeaderSize);
                }
                else
                {
                    // The driver still holds the memory: it stays allocated rather than being freed under it.
                    throw new MediaToolkitNetException(WinMm.BackendName, "the driver did not finish the system exclusive message within 5 s", 0);
                }
            }
        }
        finally
        {
            if (finished)
            {
                NativeMemory.Free(header);
                NativeMemory.Free(data);
            }
        }
    }

    /// <summary>Silences every note that is sounding, on every channel.</summary>
    /// <exception cref="ObjectDisposedException">The port is closed.</exception>
    public void Reset()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_handle == 0, this);
            WinMm.midiOutReset(_handle);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_handle == 0)
            {
                return;
            }

            WinMm.midiOutReset(_handle);
            WinMm.midiOutClose(_handle);
            _handle = 0;
        }
    }
}

/// <summary>An input MIDI port, opened through WinMM.</summary>
/// <remarks>
/// WinMM calls back on a thread of its own, where it allows almost nothing, so messages are queued and the event is raised
/// from a thread of this class: a handler may take its time and may dispose the port. System exclusive messages are not
/// received.
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed unsafe class MidiInput : IDisposable
{
    private readonly Channel<MidiInputMessage> _queue = Channel.CreateUnbounded<MidiInputMessage>(
        new UnboundedChannelOptions { SingleReader = true });

    private readonly Thread _worker;
    private GCHandle _self;
    private nint _handle;
    private bool _started;
    private bool _disposed;

    /// <summary>Opens a port. Nothing arrives until <see cref="Start"/>.</summary>
    /// <param name="device">The port from <see cref="GetDevices"/>.</param>
    /// <exception cref="MediaToolkitNetException">There is no such port, or another program has it.</exception>
    public MidiInput(MidiDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _self = GCHandle.Alloc(this);
        nint handle;
        var result = WinMm.midiInOpen(&handle, (uint)device.Index, (nuint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nuint, nuint, void>)&Callback, (nuint)GCHandle.ToIntPtr(_self), WinMm.CallbackFunction);
        if (result != 0)
        {
            _self.Free();
            throw WinMm.Error($"midiInOpen ({device.Name})", result, input: true);
        }

        _handle = handle;
        _worker = new Thread(Raise) { IsBackground = true, Name = "MediaToolkitNet.Midi input" };
        _worker.Start();
    }

    /// <summary>Raised for each message that comes in, on a thread of the port's own.</summary>
    public event EventHandler<MidiInputMessage>? MessageReceived;

    /// <summary>Raised when a handler of <see cref="MessageReceived"/> throws. The port goes on.</summary>
    public event EventHandler<MediaToolkitNetException>? Failed;

    /// <summary>The input ports.</summary>
    public static IReadOnlyList<MidiDevice> GetDevices()
    {
        var devices = new List<MidiDevice>();
        var caps = stackalloc byte[WinMm.CapsSize];
        for (var i = 0u; i < WinMm.midiInGetNumDevs(); i++)
        {
            if (WinMm.midiInGetDevCapsW(i, caps, WinMm.CapsSize) == 0)
            {
                devices.Add(new MidiDevice((int)i, WinMm.NameIn(caps)));
            }
        }

        return devices;
    }

    /// <summary>Starts receiving; the timestamps count from here.</summary>
    /// <exception cref="ObjectDisposedException">The port is closed.</exception>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            return;
        }

        var result = WinMm.midiInStart(_handle);
        if (result != 0)
        {
            throw WinMm.Error("midiInStart", result, input: true);
        }

        _started = true;
    }

    /// <summary>Stops receiving. What was queued is still raised.</summary>
    public void Stop()
    {
        if (_disposed || !_started)
        {
            return;
        }

        WinMm.midiInStop(_handle);
        _started = false;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        // Once the port is closed WinMM calls nothing, so the handle to this object can go.
        WinMm.midiInReset(_handle);
        WinMm.midiInClose(_handle);
        _handle = 0;
        _self.Free();
        _queue.Writer.TryComplete();
        if (Thread.CurrentThread != _worker)
        {
            _worker.Join();
        }
    }

    // What WinMM hands over for a short message: dwParam1 is the packed message, dwParam2 the time in milliseconds.
    internal void Deliver(uint packed, uint milliseconds) =>
        _queue.Writer.TryWrite(new MidiInputMessage(MidiMessage.FromPacked(packed), TimeSpan.FromMilliseconds(milliseconds)));

    [UnmanagedCallersOnly(CallConvs = [typeof(System.Runtime.CompilerServices.CallConvStdcall)])]
    private static void Callback(nint port, uint message, nuint instance, nuint parameter1, nuint parameter2)
    {
        // Nothing may be thrown into WinMM, and nothing here may call it.
        try
        {
            if (message is WinMm.InputData or WinMm.InputMoreData && GCHandle.FromIntPtr((nint)instance).Target is MidiInput input)
            {
                input.Deliver((uint)parameter1, (uint)parameter2);
            }
        }
        catch (Exception)
        {
            // The port is being closed, or the queue is.
        }
    }

    private void Raise()
    {
        var reader = _queue.Reader;
        while (reader.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (reader.TryRead(out var message))
            {
                try
                {
                    MessageReceived?.Invoke(this, message);
                }
                catch (Exception ex)
                {
                    SafeEvents.RaiseFailed(Failed, this, new MediaToolkitNetException(WinMm.BackendName, $"a MessageReceived handler threw: {ex.Message}", 0));
                }
            }
        }
    }
}
