using System.IO;
using Eso.Studio.Services;
using Xunit;

namespace Eso.Studio.Tests;

public sealed class ExportTargetPolicyTests
{
    [Theory]
    [InlineData("exFAT")]
    [InlineData("FAT32")]
    [InlineData("NTFS")]
    [InlineData("ReFS")]
    public void SparseExport_AcceptsOnlyNtfsAndRefs(string format)
    {
        bool accepted = ExportTargetPolicy.IsSparseCapable(format);
        Assert.Equal(format is "NTFS" or "ReFS", accepted);
    }

    [Fact]
    public void SparseExport_RejectsExFatBeforeConfirmation()
    {
        IOException ex = Assert.Throws<IOException>(() =>
            ExportTargetPolicy.ValidateFormat("exFAT", "Whole IMG export", rejectFat32: true, requireSparseFilesystem: true));
        Assert.Contains("NTFS", ex.Message);
        Assert.Contains("exFAT", ex.Message);
    }

    [Fact]
    public void NonSparseExport_AllowsExFatButRejectsFat32()
    {
        ExportTargetPolicy.ValidateFormat("exFAT", "Whole VHDX export", rejectFat32: true, requireSparseFilesystem: false);
        Assert.Throws<IOException>(() =>
            ExportTargetPolicy.ValidateFormat("FAT32", "Whole VHDX export", rejectFat32: true, requireSparseFilesystem: false));
    }
}
