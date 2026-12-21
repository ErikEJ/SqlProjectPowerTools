using System.Collections.Generic;
using System.Runtime.Serialization;

namespace DacFXToolLib.Common;

[DataContract]
public sealed class ProjectUpdateResult
{
    [DataMember]
    public string BackupDirectory { get; set; }

    [DataMember]
    public IList<ProjectUpdateFile> Files { get; set; }
}
