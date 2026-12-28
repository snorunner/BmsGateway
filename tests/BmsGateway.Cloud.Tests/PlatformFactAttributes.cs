namespace BmsGateway.Cloud.Tests;

/// <summary>A test that is reported as skipped on anything but Windows.</summary>
public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows())
            Skip = "Requires Windows.";
    }
}

/// <summary>A test that is reported as skipped on Windows.</summary>
public sealed class UnixFactAttribute : FactAttribute
{
    public UnixFactAttribute()
    {
        if (OperatingSystem.IsWindows())
            Skip = "Requires Linux or macOS.";
    }
}
