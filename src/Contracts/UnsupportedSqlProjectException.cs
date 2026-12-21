using System;

namespace DacFXToolLib.Common;

public sealed class UnsupportedSqlProjectException : NotSupportedException
{
    public UnsupportedSqlProjectException(string message)
        : base(message)
    {
    }
}
