namespace DacFXToolLib;

public sealed record StagedProjectFileChange(string RelativePath, ReadOnlyMemory<byte>? Before, ReadOnlyMemory<byte>? After);
