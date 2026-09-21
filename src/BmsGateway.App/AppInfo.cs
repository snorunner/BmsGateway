using System.Reflection;

namespace BmsGateway.App;

public static class AppInfo
{
    public static String GetAppVersion()
    {
        var version = Assembly
            .GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion
            ??
            "VersionNotFound";

        return version;
    }
}
