// SPDX-License-Identifier: MIT
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Plakette.Tests.Ai;

/// <summary>
/// C9 Abnahme 10: <c>ModelContextProtocol.Core</c> in fester Version 2.4.1 (E8), nur im Projekt der App und ohne das
/// Hauptpaket; <c>THIRD-PARTY-NOTICES.txt</c> nennt es mit Apache-2.0 und jedes Paket, das es mitbringt, mit der Version, die
/// gebaut wird (aus der deps.json der Tests). Die Prüfung gegen einen Publish-Ordner macht <c>packaging/check-notices.py</c>.
/// </summary>
public sealed class AiNoticesTests
{
    private static readonly string[] Packages =
        ["ModelContextProtocol.Core", "Microsoft.Extensions.AI.Abstractions", "Microsoft.Extensions.Logging.Abstractions", "Microsoft.Extensions.DependencyInjection.Abstractions"];

    [Fact]
    public void Paket_in_fester_Version_nur_in_der_App()
    {
        var root = McpTestHost.RepositoryRoot();
        var app = XDocument.Load(Path.Combine(root, "src", "Plakette", "Plakette.csproj"));
        var reference = app.Descendants("PackageReference").Single(p => (string?)p.Attribute("Include") == "ModelContextProtocol.Core");
        Assert.Equal("2.4.1", (string?)reference.Attribute("Version"));
        Assert.DoesNotContain(app.Descendants("PackageReference"), p => (string?)p.Attribute("Include") == "ModelContextProtocol");
        var core = File.ReadAllText(Path.Combine(root, "src", "Plakette.Core", "Plakette.Core.csproj"));
        Assert.DoesNotContain("ModelContextProtocol", core, StringComparison.Ordinal);
    }

    [Fact]
    public void Notices_nennen_jedes_neue_Paket_mit_Version_und_Lizenz()
    {
        var notices = File.ReadAllText(Path.Combine(McpTestHost.RepositoryRoot(), "THIRD-PARTY-NOTICES.txt"));
        var listing = notices[..notices.IndexOf("\nA. Apache License", StringComparison.Ordinal)];
        var deps = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Plakette.Tests.deps.json")))!;
        var libraries = deps["libraries"]!.AsObject().Select(p => p.Key).ToList();
        foreach (var package in Packages)
        {
            var key = libraries.Single(l => l.StartsWith(package + "/", StringComparison.Ordinal));
            var version = key[(package.Length + 1)..];
            Assert.Contains(package, listing, StringComparison.Ordinal);
            Assert.Contains(version, listing, StringComparison.Ordinal);
            Assert.Contains(package + ".dll", listing, StringComparison.Ordinal);
        }
        Assert.Contains("ModelContextProtocol.Core 2.4.1", listing, StringComparison.Ordinal);
        Assert.Contains("Licence: Apache License, Version 2.0 (section A). The NuGet package ships no NOTICE file.", listing, StringComparison.Ordinal);
        Assert.Contains("A. Apache License, Version 2.0", notices, StringComparison.Ordinal);
    }
}
