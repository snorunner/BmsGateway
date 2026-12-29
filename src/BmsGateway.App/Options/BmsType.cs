namespace BmsGateway.App.Options;

public enum BmsType
{
    /// <summary>The 800 and 800A.</summary>
    Danfoss,

    /// <summary>The AK-SC 255 and 355.</summary>
    DanfossLegacy,

    EmersonE2,
    EmersonE3,

    /// <summary>Work in progress: built from the manual and never tested with a real console.</summary>
    VeederRootTls350,

    Mock
}
