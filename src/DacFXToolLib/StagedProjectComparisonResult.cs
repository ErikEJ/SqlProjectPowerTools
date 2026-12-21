using DacFXToolLib.Common;

namespace DacFXToolLib;

public sealed record StagedProjectComparisonResult(
    IReadOnlyList<SchemaDifferenceModel> Differences,
    IReadOnlyList<StagedProjectFileChange> Files);
