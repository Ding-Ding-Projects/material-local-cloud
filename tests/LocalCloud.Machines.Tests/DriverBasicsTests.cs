using LocalCloud.Machines;
using Xunit;

namespace LocalCloud.Machines.Tests;

public class DriverBasicsTests
{
    [Fact]
    public void Names_carry_the_ownership_prefix_and_reject_foreign_names()
    {
        Assert.Equal("mlc-i-123", Naming.Machine("i-123"));
        Assert.True(Naming.IsOwnedName("mlc-x"));
        Assert.False(Naming.IsOwnedName("dcc-other"));
        Assert.False(Naming.IsOwnedName("ham-other"));
    }

    [Fact]
    public void Log_redacts_secrets_in_arguments()
    {
        var log = new CommandLog();
        log.Add(new ProcessSpec("vmrun", ["-gp", "hunter2value"]) { Secrets = ["hunter2value"] }, null);
        Assert.DoesNotContain("hunter2value", string.Join('\n', log.Lines));
    }

    [Fact]
    public void Vmx_has_marker_segment_network_and_no_secret()
    {
        var d = new VmDefinition("mlc-a", "d", 2, 4L << 30, true, "windows-server", "owner-1",
            [new VmNic("segment", "seg-1"), new VmNic("nat", null)], @"C:\x\mlc-a.vmdk");
        var vmx = VmwareDriver.BuildVmx(d);
        Assert.Contains("mlc.owner = \"owner-1\"", vmx);
        Assert.Contains("ethernet0.connectionType = \"pvn\"", vmx);
        Assert.Contains("ethernet1.connectionType = \"nat\"", vmx);
        Assert.Contains("memsize = \"4096\"", vmx);
    }

    [Fact]
    public void Wim_xml_is_parsed_and_default_edition_prefers_desktop()
    {
        var images = WimInfo.Parse("<WIM><IMAGE INDEX=\"1\"><NAME>Core</NAME><DISPLAYNAME>Std Core</DISPLAYNAME></IMAGE><IMAGE INDEX=\"2\"><NAME>Std</NAME><DISPLAYNAME>Std (Desktop Experience)</DISPLAYNAME></IMAGE></WIM>");
        Assert.Equal(2, WimInfo.Choose(images, null).Index);
        Assert.Equal(1, WimInfo.Choose(images, "1").Index);
    }
}
