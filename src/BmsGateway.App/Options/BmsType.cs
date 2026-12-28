namespace BmsGateway.App.Options;

public enum BmsType
{
    Danfoss,
    EmersonE2,
    EmersonE3,

    /// <summary>Work in progress: built from the manual and never tested with a real console.</summary>
    VeederRootTls350,

    Mock
}
