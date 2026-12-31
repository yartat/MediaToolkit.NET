#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using MediaToolkitNet.Abstractions.Formats;

namespace MediaToolkitNet.Windows;

/// <summary>Changes a block of sound in place, inside the audio path of a <see cref="MediaFoundationPlayer"/>.</summary>
/// <param name="format">The format of the block: interleaved F32 or S16.</param>
/// <param name="timestamp">Where the block is in the media. It is ahead of the clock by what the engine has buffered.</param>
/// <param name="samples">The block's bytes, to be changed where they are; the length does not change.</param>
public delegate void AudioFilterHandler(in AudioFormat format, TimeSpan timestamp, Span<byte> samples);
