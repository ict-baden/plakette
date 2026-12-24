// SPDX-License-Identifier: MIT
namespace Plakette.Tests.TestSupport;

/// <summary>Test, der als root unter Linux/macOS nicht gilt (z. B. im Container): root darf Richtlinien anlegen.</summary>
public sealed class NotRootFactAttribute : FactAttribute
{
    public NotRootFactAttribute()
    {
        if (!OperatingSystem.IsWindows() && Environment.IsPrivilegedProcess) Skip = "Gilt nicht für root";
    }
}
