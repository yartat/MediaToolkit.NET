#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

namespace MediaToolkitNet.Windows;

/// <summary>A clockwise turn of a picture by quarters.</summary>
public enum VideoRotation
{
    /// <summary>As it is.</summary>
    None,

    /// <summary>A quarter turn clockwise.</summary>
    Rotate90,

    /// <summary>Upside down.</summary>
    Rotate180,

    /// <summary>A quarter turn counterclockwise.</summary>
    Rotate270,
}
