using System.Collections.Generic;
using System.Runtime.Serialization;

namespace DacFXToolLib.Common;

[DataContract]
public sealed class ProjectUpdatePreview
{
    public static string ConnectionEnvironmentVariable => "SQLPROJECT_COMPARE_CONNECTION";

    [DataMember]
    public int Version { get; set; }

    [DataMember]
    public string ProjectPath { get; set; }

    [DataMember]
    public string Configuration { get; set; }

    [DataMember]
    public string Platform { get; set; }

    [DataMember]
    public string ProjectHash { get; set; }

    [DataMember]
    public string SchemaProvider { get; set; }

    [DataMember]
    public IList<ProjectUpdateInput> Inputs { get; set; }

    [DataMember]
    public IList<SchemaDifferenceModel> Differences { get; set; }

    [DataMember]
    public IList<ProjectUpdateFile> Files { get; set; }
}
