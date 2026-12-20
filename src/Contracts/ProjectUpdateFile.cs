using System.Runtime.Serialization;

namespace DacFXToolLib.Common;

[DataContract]
public sealed class ProjectUpdateFile
{
    [DataMember]
    public string Path { get; set; }

    [DataMember]
    public string Action { get; set; }

    [DataMember]
    public string BeforeHash { get; set; }

    [DataMember]
    public string AfterHash { get; set; }
}
