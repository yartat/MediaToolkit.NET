#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MediaToolkitNet.Windows.Native;

/// <summary>Listing Media Foundation transforms and registering one for this process.</summary>
[SupportedOSPlatform("windows")]
internal static unsafe partial class Transforms
{
    public static readonly Guid CategoryVideoDecoder = new("d6c02d4b-6833-45b4-971a-05a4b04bab91");
    public static readonly Guid CategoryAudioDecoder = new("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7");

    // mftransform.h.
    public static readonly Guid FriendlyName = new("314ffbae-5b41-4c95-9c19-4e7d586face3");
    public static readonly Guid TransformClsid = new("6821c42b-65a4-4e82-99bc-9a88205ecd0c");
    public static readonly Guid HardwareUrl = new("2fb866ac-b078-4942-ab6c-003d05cda674");

    public static readonly Guid IidUnknown = new("00000000-0000-0000-c000-000000000046");
    public static readonly Guid IidClassFactory = new("00000001-0000-0000-c000-000000000046");
    public static readonly Guid IidSinkWriterEx = new("588d72ab-5bc1-496a-8714-b70617141b25");

    // MFT_ENUM_FLAG.
    public const uint SyncMft = 0x1;
    public const uint AsyncMft = 0x2;
    public const uint SortAndFilter = 0x40;

    // IMFSinkWriterEx : IMFSinkWriter, whose methods end at GetStatistics (13).
    public const int SinkWriterGetTransformForStream = 14;

    // IMFTransform : IUnknown: GetStreamLimits 3 ... GetAttributes 8.
    public const int TransformGetAttributes = 8;

    [LibraryImport("mfplat.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int MFTRegisterLocal(
        void* factory, Guid* category, string name, uint flags,
        uint inputCount, MfApi.RegisterTypeInfo* inputs, uint outputCount, MfApi.RegisterTypeInfo* outputs);

    [LibraryImport("mfplat.dll")]
    public static partial int MFTUnregisterLocal(void* factory);
}
