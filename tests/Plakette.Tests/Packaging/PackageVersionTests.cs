// SPDX-License-Identifier: MIT
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Plakette.Tests.Ai;

namespace Plakette.Tests.Packaging;

/// <summary>
/// Paketstände und Mindestversionen, die an mehreren Stellen des Repositorys stehen und zusammenpassen müssen. Ob die
/// fertigen Pakete dazu passen, prüfen <c>packaging/check-notices.py</c> und <c>packaging/check-natives.sh</c> im vollen Build.
/// </summary>
public sealed class PackageVersionTests
{
    // PDFium liest fremde PDF-Dateien. Ältere Fassungen enthalten Speicherfehler, die Chrome im November und Dezember
    // 2026 behoben hat, die letzten in 159.0.8154.107 (u. a. CVE-2026-121113, -121166, -147964, -148027).
    private const int MinimumPdfium = 162;

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([McpTestHost.RepositoryRoot(), .. path]));

    [Fact]
    public void PDFium_ist_auf_jedem_System_dieselbe_behobene_Fassung()
    {
        var packages = XDocument.Parse(Read("src", "Plakette.Core", "Plakette.Core.csproj")).Descendants("PackageReference")
            .Where(p => ((string?)p.Attribute("Include"))?.StartsWith("bblanchon.PDFium.", StringComparison.Ordinal) == true)
            .ToDictionary(p => (string)p.Attribute("Include")!, p => (string)p.Attribute("Version")!);

        Assert.Equal(["bblanchon.PDFium.Linux", "bblanchon.PDFium.Win32", "bblanchon.PDFium.macOS"], packages.Keys.Order(StringComparer.Ordinal));
        var version = Assert.Single(packages.Values.Distinct());
        Assert.True(int.Parse(version.Split('.')[0], CultureInfo.InvariantCulture) >= MinimumPdfium, version);
        Assert.Contains($"17. PDFium {version} ", Read("THIRD-PARTY-NOTICES.txt"), StringComparison.Ordinal);
    }

    /// <summary>
    /// PDFium verlangt ab 152 macOS 13. Info.plist (danach richtet sich auch check-natives.sh), der eigene Bau von zxing-cpp,
    /// README, Installationsanleitung und Release-Text müssen dieselbe Mindestversion nennen.
    /// </summary>
    [Fact]
    public void MacOS_Mindestversion_steht_ueberall_gleich()
    {
        var plist = Regex.Match(Read("packaging", "macos", "Info.plist"), "<key>LSMinimumSystemVersion</key><string>([0-9]+)\\.0</string>").Groups[1].Value;
        Assert.True(int.TryParse(plist, NumberStyles.None, CultureInfo.InvariantCulture, out int minimum) && minimum >= 13, plist);

        Assert.Contains($"\nMACOS_MIN={plist}.0\n", Read("packaging", "zxing", "versions.env").ReplaceLineEndings("\n"), StringComparison.Ordinal);
        Assert.Contains($"alt=\"macOS {plist} or later", Read("README.md"), StringComparison.Ordinal);
        Assert.Contains($"badge/macOS-{plist}%2B-", Read("README.md"), StringComparison.Ordinal);
        Assert.Contains($"macOS {plist} or later (Apple Silicon and Intel)", Read("docs", "installation.md"), StringComparison.Ordinal);
        Assert.Contains($"**macOS** ({plist} or later;", Read(".github", "scripts", "release-notes.ps1"), StringComparison.Ordinal);
    }
}
