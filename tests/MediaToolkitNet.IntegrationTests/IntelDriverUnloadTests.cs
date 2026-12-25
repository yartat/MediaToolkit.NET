#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using FluentAssertions;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// The Intel driver unloads IntelControlLib.dll with the last Direct3D 11 device and can then run its code, which ends
/// the process. The crash itself comes at random; the unloading it needs does not.
/// </summary>
public class IntelDriverUnloadTests
{
    [WindowsFact]
    public void TheIntelLibraryStaysLoadedAfterTheDeviceIsGone()
    {
        var outcome = ChildProbe.Run("intel-driver-unload", "-");

        outcome.ExitCode.Should().Be(0, outcome.Output);

        // A machine with no Intel adapter, or an Intel driver without the library, has nothing to keep loaded.
        if (outcome.Value("during") == "True")
        {
            outcome.Value("after").Should().Be("True", outcome.Output);
        }
    }
}
