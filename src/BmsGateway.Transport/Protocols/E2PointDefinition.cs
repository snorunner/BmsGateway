namespace BmsGateway.Transport.Protocols;

public sealed record E2PointDefinition(
    int CellType,
    string Name,
    int Index
);