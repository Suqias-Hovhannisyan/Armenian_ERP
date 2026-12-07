namespace Retail.Contracts;

public sealed record PosRegister(string Code, string Name, string? DeviceModel, DateTimeOffset? ActiveSince = null);

public sealed record SavePosRegister(string Code, string Name, string? DeviceModel, string? Password);
public sealed record OpenRegisterSession(string Code, string Password);
public sealed record RegisterSession(Guid Id, string RegisterCode, DateTimeOffset OpenedAtUtc, DateTimeOffset? ClosedAtUtc, decimal? NetCashAmd = null);
