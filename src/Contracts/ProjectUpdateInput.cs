using System.Runtime.Serialization;

namespace DacFXToolLib.Common;

[DataContract]
public sealed class ProjectUpdateInput
{
    [DataMember]
    public string Path { get; set; }

    [DataMember]
    public string Hash { get; set; }
}
