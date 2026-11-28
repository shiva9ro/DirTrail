using DirTrail.Services;
using Xunit;

namespace DirTrail.Tests;

public class PortableLocationTests
{
    [Fact]
    public void MountedUsbVolumeIsNotListedAsPortableDevice()
    {
        Assert.True(PortableLocation.IsMountedVolumeDevice(@"\\?\STORAGE#Volume#_??_USBSTOR#Disk&Ven_SanDisk&Prod_Ultra"));
        Assert.False(PortableLocation.IsMountedVolumeDevice(@"\\?\USB#VID_18D1&PID_4EE1#Phone"));
    }
}
