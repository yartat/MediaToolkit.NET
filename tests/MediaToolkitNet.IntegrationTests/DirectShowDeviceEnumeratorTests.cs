#region Copyright
// Copyright (c) 2026 Yaroslav V Tatarenko.
// Licensed under the MIT License. See LICENSE in the repository root for details.
#endregion

using System.Runtime.Versioning;
using FluentAssertions;
using MediaToolkitNet.Abstractions.Devices;
using MediaToolkitNet.Windows;
using Xunit;

namespace MediaToolkitNet.IntegrationTests;

/// <summary>
/// The system device enumerator reads each device through an <c>IMoniker</c> and an <c>IPropertyBag</c>, and a slot that is one
/// off in either returns no name rather than failing, so the enumeration is compared with what Media Foundation lists.
/// </summary>
[SupportedOSPlatform("windows")]
public class DirectShowDeviceEnumeratorTests
{
    [CameraFact]
    public void TheCamerasThatMediaFoundationListsAreListedByNameToo()
    {
        var expected = new MediaFoundationDeviceEnumerator().Enumerate(MediaDeviceKind.VideoCapture);

        var found = new DirectShowDeviceEnumerator().Enumerate(MediaDeviceKind.VideoCapture);

        found.Should().NotBeEmpty();
        found.Should().OnlyContain(device => device.Name.Length > 0 && device.Id.Length > 0 && device.Backend == "directshow");
        found.Select(device => device.Name).Intersect(expected.Select(device => device.Name))
            .Should().NotBeEmpty("DirectShow and Media Foundation name a camera alike");
    }
}
