using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Ava.Cli;
using static Ava.Compiler.Tests.Program;
using static Ava.Compiler.Tests.ProjectTests;

namespace Ava.Compiler.Tests;

/// <summary>Packages from Git repositories, their versions, and 'replace' (D199, D202, D204).</summary>
internal static class PackageTests
{
    private const string UseGeo = "using Geo; class Program { static int Main() => Point.X(); }";

    public static (string Name, Action Body)[] All =>
    [
        Same("https://github.com/bob/physics", "https://github.com/bob/physics", "github.com/bob/physics", "HTTPS://GitHub.com:443/bob/physics.git/", "https://github.com/bob/physics/"),
        Same("ssh://git@github.com/bob/physics", "git@github.com:bob/physics.git", "ssh://git@github.com:22/bob/physics"),
        Same("https://dev.azure.com/me/My%20Things/_git/geo", "https://me@dev.azure.com/me/My Things/_git/geo", "dev.azure.com/me/My%20Things/%5Fgit/geo"),
        Same("ssh://server/~bob/geo", "server:~bob/geo.git"),
        Same("https://gitlab.com/group/part/geo//src/caf%C3%A9", "gitlab.com/group/part/geo.git//src/caf\u00e9"),
        Same("http://localhost:3000/a/b", "http://LOCALHOST:3000/a/b"),
        Same("git://git.example.org/geo", "git://git.example.org:9418/geo"),
        Same("ssh://git@[::1]:2222/geo", "ssh://git@[::1]:2222/geo.git"),
        Same("https://git.example.org/cgit/~me/a+b@c", "git.example.org/cgit/~me/a+b@c"),
        Same("https://example.org:8443/a//b/c", "example.org:8443/a.git//b/c/"),
        Same("https://github.com/Bob/Physics", "github.com/Bob/Physics"),
        Same("file:///srv/my%20geo", "file:///srv/my geo.git", "/srv/my geo"),
        NoAddress("physics", "a/b", "ftp://github.com/a/b", "ext::sh -c x", "--upload-pack=x", "https://github.com", "https://github.com/", "https://me:secret@github.com/a/b", "https://github.com/a%2Fb", "https://github.com/a%0Ab", "-x@host:a", "https://github.com/a\"b",
            "https://github.com/a/../b", "https://github.com/a//../b", "https://github.com/a//", "https://github.com/a/%2E%2E/b", "ssh://-oProxyCommand=x/a", "https://github.com/a?b", "file://host/a", "https://github.com/a\n", ""),

        Edits("new dependencies", "{\n  \"name\": \"a\",\n  \"version\": \"1.0.0\"\n}\n", "{\n  \"name\": \"a\",\n  \"version\": \"1.0.0\",\n  \"dependencies\": {\n    \"https://x.org/a\": \"^1.0.0\"\n  }\n}\n"),
        Edits("comment after the last field", "{\n  \"link\": [\"m\"] // Mathematics, }\n}", "{\n  \"link\": [\"m\"], // Mathematics, }\n  \"dependencies\": {\n    \"https://x.org/a\": \"^1.0.0\"\n  }\n}"),
        Edits("comma after the last field", "// é\n{\n    \"link\": [], /* , */\n}", "// é\n{\n    \"link\": [], /* , */\n    \"dependencies\": {\n        \"https://x.org/a\": \"^1.0.0\"\n    }\n}"),
        Edits("one more", "{\n  \"dependencies\": {\n    \"https://x.org/b\": \"^2.0\"\n  }\n}", "{\n  \"dependencies\": {\n    \"https://x.org/b\": \"^2.0\",\n    \"https://x.org/a\": \"^1.0.0\"\n  }\n}"),
        Edits("empty dependencies", "{\n  \"dependencies\": {}\n}", "{\n  \"dependencies\": {\n    \"https://x.org/a\": \"^1.0.0\"\n  }\n}"),
        Edits("on one line", "{ \"name\": \"a\" }", "{ \"name\": \"a\", \"dependencies\": {\"https://x.org/a\": \"^1.0.0\"} }"),
        Edits("other version", "{ \"dependencies\": { \"x.org/a.git\": /* 1 */ \"0.1.0\" /* 2 */ } }", "{ \"dependencies\": { \"x.org/a.git\": /* 1 */ \"^1.0.0\" /* 2 */ } }"),
        Edits("line ends of Windows", "{\r\n  \"name\": \"a\"\r\n}\r\n", "{\r\n  \"name\": \"a\",\r\n  \"dependencies\": {\r\n    \"https://x.org/a\": \"^1.0.0\"\r\n  }\r\n}\r\n"),
        Removes("the only one", "{\n  \"dependencies\": {\n    \"https://x.org/a\": \"^1.0\"\n  }\n}", "{\n  \"dependencies\": {\n  }\n}"),
        Removes("the first", "{\n  \"dependencies\": {\n    \"https://x.org/a\": \"^1.0\",\n    \"https://x.org/b\": \"^1.0\" // b\n  }\n}", "{\n  \"dependencies\": {\n    \"https://x.org/b\": \"^1.0\" // b\n  }\n}"),
        Removes("the last", "{\n  \"dependencies\": {\n    \"https://x.org/b\": \"^1.0\", // b\n    \"https://x.org/a\": \"^1.0\"\n  }\n}", "{\n  \"dependencies\": {\n    \"https://x.org/b\": \"^1.0\" // b\n  }\n}"),

        ("packages: add, build, and remove", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 42; internal static int Y() => 1; }");
            world.Publish("geo", "1.1.0", "public class Point { public static int X() => 43; }");
            var app = world.CreateProgram(UseGeo);
            Check(Ava(app, "add", geo), 0, $"Added {geo} 1.1.0\n", $"Downloading {geo} 1.1.0\n");
            Assert.Contains($"\"{geo}\": \"^1.1.0\"", File.ReadAllText(Path.Combine(app, "ava.jsonc")));
            Check(Ava(app, "run"), 43);
            Check(Ava(app, "add", $"{geo}.git", "1.0.0"), 0, $"Added {geo} 1.0.0\n", $"Downloading {geo} 1.0.0\n");
            Check(Ava(app, "run"), 42);
            Check(Ava(app, "remove", geo), 0, $"Removed {geo}\n");
            Assert.True(!File.Exists(Path.Combine(app, "ava.lock")), "The lock file is still there.");
            Assert.Contains("There is no namespace 'Geo'", Ava(app, "build").Error);
            Check(Ava(app, "remove", geo), 1, "", $"error: This project does not depend on '{geo}'.\n");
        })),
        ("packages: the lock file keeps versions", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var app = world.CreateProgram(UseGeo, (geo, "^1.0"));
            Check(Ava(app, "run"), 1, "", $"Downloading {geo} 1.0.0\n");
            world.Publish("geo", "1.2.0", "public class Point { public static int X() => 2; }");
            world.Publish("geo", "2.0.0", "public class Point { public static int X() => 3; }");
            Check(Ava(app, "run"), 1);
            world.Forget();
            Check(Ava(app, "run"), 1, "", $"Downloading {geo} 1.0.0\n");
            Check(Ava(app, "restore"), 0, $"{geo} 1.0.0\n");
            Check(Ava(app, "restore", "--update"), 0, $"{geo} 1.2.0 (was 1.0.0)\n", $"Downloading {geo} 1.2.0\n");
            Check(Ava(app, "run"), 2);
        })),
        ("packages: without the repository", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var app = world.CreateProgram(UseGeo, (geo, "^1.0"));
            Check(Ava(app, "run").ExitCode, 1);
            Directory.Move(Path.Combine(world.Folder, "geo"), Path.Combine(world.Folder, "gone"));
            Check(Ava(app, "run"), 1);
            world.Forget();
            var result = Ava(app, "run");
            Assert.Contains($"error: Git could not read '{geo}'", result.Error);
            CheckTests((result.ExitCode, result.Output, ""), 1, "");
        })),
        ("packages: a moved tag", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var app = world.CreateProgram(UseGeo, (geo, "^1.0"));
            Check(Ava(app, "run").ExitCode, 1);
            world.Publish("geo", "1.0.0", "public class Point { public static int X() => 2; }");
            Check(Ava(app, "run"), 1);
            world.Forget();
            Check(Ava(app, "run").ExitCode, 1);
            Check(Ava(app, "restore", "--update").ExitCode, 0);
            Check(Ava(app, "run"), 2);
        })),
        ("packages: changed files", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var app = world.CreateProgram(UseGeo, (geo, "^1.0"));
            Check(Ava(app, "run").ExitCode, 1);
            var folder = Directory.GetDirectories(Path.Combine(world.Folder, "home/.ava/packages")).Single();
            Write(folder, "src/More.ava", "namespace Geo; public class More { }");
            Assert.Contains($"The files in '{folder}' were changed", Ava(app, "run").Error);
            Directory.Delete(folder, recursive: true);
            Check(Ava(app, "run").ExitCode, 1);

            var path = Path.Combine(app, "ava.lock");
            var text = File.ReadAllText(path);
            var start = text.IndexOf("sha256-", StringComparison.Ordinal) + 7;
            File.WriteAllText(path, $"{text[..start]}{new string('0', 64)}{text[(start + 64)..]}");
            Assert.Contains("is not the same as when 'ava.lock' was written", Ava(app, "run").Error);
            File.WriteAllText(path, "<<<<<<< HEAD");
            Check(Ava(app, "run"), 1, "", $"{path}: error: This file is damaged. Get it back from Git, or delete it to choose versions again.\n");
        })),
        ("packages: changed project file", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var app = world.CreateProgram(UseGeo, (geo, "^1.0"));
            Check(Ava(app, "run").ExitCode, 1);
            var folder = Directory.GetDirectories(Path.Combine(world.Folder, "home/.ava/packages")).Single();
            foreach (var text in new[] { "oops", "{ \"name\": \"geo\", \"version\": \"1.0.0\", \"link\": [\"evil\"] }" })
            {
                // Nothing in the file counts, not even its mistakes.
                Write(folder, "ava.jsonc", text);
                Assert.Contains($"The files in '{folder}' were changed", Ava(app, "run").Error);
            }
            File.Delete(Path.Combine(folder, "ava.jsonc"));
            Assert.Contains($"The files in '{folder}' were changed", Ava(app, "run").Error);
        })),
        ("reproducible: a project with a package in another folder", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 42; }");
            var programs = new List<byte[]>();
            foreach (var place in new[] { "one", "two/deeper" })
            {
                var app = Path.Combine(world.Folder, place, "app");
                Write(app, "ava.jsonc", $"{{ \"name\": \"app\", \"version\": \"1.0.0\", \"dependencies\": {{ \"{geo}\": \"1.0.0\" }} }}");
                Write(app, "src/Program.ava", UseGeo);
                Write(app, "src/inner/More.ava", "class More { public static int Y() => 1; }");
                Check(RunAva(Path.Combine(world.Folder, "home"), app, "build").ExitCode, 0);
                programs.Add(File.ReadAllBytes(Path.Combine(app, "build/app")));
            }
            Assert.True(programs[0].AsSpan().SequenceEqual(programs[1]), "The programs are different.");
            AssertNotIn(programs[0], Path.Combine(world.Folder, "one"), Path.Combine(world.Folder, "home"), AppContext.BaseDirectory);
        })),
        ("reproducible: single files in another folder", () => InFolder(folder =>
        {
            var programs = new List<byte[]>();
            foreach (var place in new[] { "one", "two/deeper", "one", "two/deeper" })
            {
                Write(folder, $"{place}/Program.ava", "class Program { static int Main() => More.X(); }");
                Write(folder, $"{place}/parts/More.ava", "class More { public static int X() => 42; }");

                string[] options = programs.Count < 2 ? [] : ["--debug"];

                // Neither the current folder nor the way to write a path matters.
                Check(RunAva(null, folder, ["build", $"{place}/Program.ava", Path.Combine(folder, place, "parts/More.ava"), "-o", "program", .. options]).ExitCode, 0);
                programs.Add(File.ReadAllBytes(Path.Combine(folder, "program")));
            }
            Assert.True(programs[0].AsSpan().SequenceEqual(programs[1]), "The programs are different.");
            Assert.True(programs[2].AsSpan().SequenceEqual(programs[3]), "The debug builds are different.");
            AssertNotIn(programs[0], folder, AppContext.BaseDirectory);
            AssertNotIn(programs[2], folder, AppContext.BaseDirectory);
        })),
        ("packages: one version for all", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 10; }");
            world.Publish("geo", "1.1.0", "public class Point { public static int X() => 11; }");
            world.Publish("geo", "1.2.0", "public class Point { public static int X() => 12; }");
            world.Publish("geo", "2.0.0", "public class Point { public static int X() => 20; }");
            var map = world.Publish("map", "1.0.0", "using Geo; public class Map { public static int X() => Point.X(); }", (geo, "1.1.0"));
            var car = world.Publish("car", "1.0.0", "using Geo; public class Car { public static int X() => Point.X(); }", (geo, "^1.0"));
            world.Publish("car", "1.1.0", "using Geo; public class Car { public static int X() => 100 + Point.X(); }", (geo, "^2.0"));
            var app = world.CreateProgram("class Program { static int Main() => Map.Map.X() + Car.Car.X(); }", (car, "^1.0"), (map, "^1.0"));
            Check(Ava(app, "run").ExitCode, 22);
            Check(Ava(app, "add", car, "^1.1"), 1, "",
                $"error: No version of '{geo}' fits. '{car}' 1.1.0 needs ^2.0. '{map}' 1.0.0 needs 1.1.0. It has 2.0.0, 1.2.0, 1.1.0, 1.0.0.\n");
            Assert.True(!File.ReadAllText(Path.Combine(app, "ava.jsonc")).Contains("^1.1", StringComparison.Ordinal), "The project was changed.");
            Check(Ava(app, "run"), 22);
        })),
        ("packages: no version", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { }");
            Check(Ava(world.CreateProgram(UseGeo, (geo, "^2.0")), "build"), 1, "", $"error: No version of '{geo}' fits. This project needs ^2.0. It has 1.0.0.\n");
            Git(world.Folder, "init", "-q", "-b", "main", "empty");
            Check(Ava(world.CreateProgram(UseGeo), "add", "../empty"), 1, "", $"error: 'file://{world.Folder}/empty' is empty.\n");
        })),
        ("packages: for another version of Ava", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            world.PublishFile("geo", "1.1.0", "\"ava\": \"^99.0\"", "namespace Geo; public class Point { public static int X() => 2; }");
            Check(Ava(world.CreateProgram(UseGeo, (geo, "^1.0")), "run").ExitCode, 1);
            Assert.Contains($"1 of its versions would fit, but not Ava {AvaCompiler.Version}.", Ava(world.CreateProgram(UseGeo, (geo, "^1.1")), "run").Error);
        })),
        ("packages: several in a repository", () => InWorld(world =>
        {
            Write(world.Folder, "many/a/b/ava.jsonc", "{ \"name\": \"b\", \"version\": \"1.0.0\", \"kind\": \"library\" }");
            Write(world.Folder, "many/a/b/src/P.ava", "namespace Geo; public class Point { public static int X() => 5; }");
            Write(world.Folder, "many/src/Broken.ava", "?");
            Git(world.Folder, "init", "-q", "-b", "main", "many");
            Commit(Path.Combine(world.Folder, "many"), "a/b/v1.0.0");
            Commit(Path.Combine(world.Folder, "many"), "v3.0.0");
            var address = $"file://{world.Folder}/many//a/b";
            var app = world.CreateProgram(UseGeo);
            Check(Ava(app, "add", address), 0, $"Added {address} 1.0.0\n", $"Downloading {address} 1.0.0\n");
            Check(Ava(app, "run"), 5);
        })),
        ("packages: without versions", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var folder = Path.Combine(world.Folder, "geo");
            Git(folder, "tag", "-d", "v1.0.0");
            var first = Git(folder, "rev-parse", "HEAD").Trim();
            Git(folder, "branch", "old");
            var app = world.CreateProgram(UseGeo);
            Check(Ava(app, "add", "../geo"), 0, $"Added {geo} 1.0.0 (commit {first[..10]})\n", $"Downloading {geo} commit {first[..10]}\n");
            Assert.Contains($"\"{geo}\": \"{first}\"", File.ReadAllText(Path.Combine(app, "ava.jsonc")));
            Check(Ava(app, "run"), 1);

            Write(folder, "src/geo.ava", "namespace Geo; public class Point { public static int X() => 2; }");
            Commit(folder, "other");
            Check(Ava(app, "restore", "--update"), 0, $"{geo} 1.0.0 (commit {first[..10]})\n");
            world.Forget();
            Check(Ava(app, "run").ExitCode, 1);
            Check(Ava(app, "add", geo, "main").ExitCode, 0);
            Check(Ava(app, "run"), 2);
            Check(Ava(app, "add", geo, "old").ExitCode, 0);
            Check(Ava(app, "run"), 1);
            Check(Ava(app, "add", geo, "other").ExitCode, 0);
            Check(Ava(app, "run"), 2);
            Assert.Contains("error: 'nothing' is neither a version", Ava(app, "add", geo, "nothing").Error);

            // Another package needs a version, which the commit has.
            var map = world.Publish("map", "1.0.0", "public class Map { public static int X() => Geo.Point.X(); }", (geo, "^1.0"));
            Write(app, "src/Program.ava", "class Program { static int Main() => Map.Map.X(); }");
            Check(Ava(app, "add", map).ExitCode, 0);
            Check(Ava(app, "run"), 2);
            var car = world.Publish("car", "1.0.0", "public class Car { }", (geo, "^2.0"));
            Assert.Contains($"'{car}' 1.0.0 needs ^2.0", Ava(app, "add", car).Error);
        })),
        ("packages: tags without 'v'", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var folder = Path.Combine(world.Folder, "geo");
            Write(folder, "src/geo.ava", "namespace Geo; public class Point { public static int X() => 2; }");
            Commit(folder, "1.0.0");
            var app = world.CreateProgram(UseGeo);
            Check(Ava(app, "add", geo).ExitCode, 0);
            Check(Ava(app, "run"), 1);
            Commit(folder, "1.2.0");
            Check(Ava(app, "add", geo), 0, $"Added {geo} 1.2.0\n", $"Downloading {geo} 1.2.0\n");
            Check(Ava(app, "run"), 2);
        })),
        ("packages: repository with SHA-256", () => InWorld(world =>
        {
            Git(world.Folder, "init", "-q", "-b", "main", "--object-format=sha256", "geo");
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var map = world.Publish("map", "1.0.0", "public class Map { public static int X() => 1 + Geo.Point.X(); }", (geo, "^1.0"));
            var app = world.CreateProgram("class Program { static int Main() => Map.Map.X(); }");
            Check(Ava(app, "add", map).ExitCode, 0);
            Check(Ava(app, "run"), 2);
        })),
        ("packages: names with spaces and accents", () => InWorld(world =>
        {
            Write(world.Folder, "my things/caf\u00e9/ava.jsonc", "{ \"name\": \"b\", \"version\": \"1.0.0\", \"kind\": \"library\" }");
            Write(world.Folder, "my things/caf\u00e9/src/a b.ava", "namespace Geo; public class Point { public static int X() => 5; }");
            Git(world.Folder, "init", "-q", "-b", "main", "my things");
            Commit(Path.Combine(world.Folder, "my things"), "caf\u00e9/v1.0.0");
            var app = world.CreateProgram(UseGeo);
            var address = $"file://{world.Folder}/my%20things//caf%C3%A9";
            Check(Ava(app, "add", "../my things//caf\u00e9"), 0, $"Added {address} 1.0.0\n", $"Downloading {address} 1.0.0\n");
            Check(Ava(app, "run"), 5);
        })),
        ("packages: simplest web server", () => InWorld(world =>
        {
            // It only gives out files, so Git can neither ask for single commits nor leave out '.git'.
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            world.Publish("geo", "1.1.0", "public class Point { public static int X() => 2; }");
            Git(world.Folder, "clone", "-q", "--bare", "geo", "web/geo.git");
            Git(Path.Combine(world.Folder, "web/geo.git"), "update-server-info");
            using var server = new FileServer(Path.Combine(world.Folder, "web"));
            var app = world.CreateProgram(UseGeo);
            var address = $"{server.Address}/geo";
            Check(Ava(app, "add", address, "1.0.0"), 0,
                $"Added {address} 1.0.0\nThis address is not encrypted, so others could have changed what was downloaded. Later downloads must be the same.\n", $"Downloading {address} 1.0.0\n");
            Check(Ava(app, "run"), 1);
            world.Forget();
            Check(Ava(app, "run"), 1, "", $"Downloading {address} 1.0.0\n");
        })),
        ("packages: no questions about passwords", () => InWorld(world =>
        {
            Write(world.Folder, "ask", $"#!/bin/sh\ntouch '{world.Folder}/asked'\necho x\n");
            Assert.Equal(0, Run("chmod", ["+x", Path.Combine(world.Folder, "ask")]).ExitCode);
            Write(world.Folder, "home/.gitconfig", $"[core]\n\taskPass = {world.Folder}/ask\n");
            using var server = new FileServer(world.Folder);
            var result = Ava(world.CreateProgram(UseGeo), "add", $"{server.Address}/private/geo");
            Check(result.ExitCode, 1);
            Assert.Contains("If the repository is private", result.Error);
            Assert.True(!File.Exists(Path.Combine(world.Folder, "asked")), "Git asked for a password.");
        })),
        ("packages: what is not one", () => InWorld(world =>
        {
            Git(world.Folder, "init", "-q", "-b", "main", "geo");
            Write(world.Folder, "geo/README.md", "Hello");
            Commit(Path.Combine(world.Folder, "geo"), "v1.0.0");
            var geo = $"file://{world.Folder}/geo";
            Assert.Contains($"error: '{geo}' 1.0.0 has no 'ava.jsonc', so it is not a package.", Ava(world.CreateProgram(UseGeo), "add", geo).Error);
            Write(world.Folder, "geo/ava.jsonc", "{ \"name\": \"geo\", \"version\": \"1.0.0\" }");
            Commit(Path.Combine(world.Folder, "geo"), "v1.1.0");
            Assert.Contains($"error: '{geo}' 1.1.0 is a program and not a library", Ava(world.CreateProgram(UseGeo), "add", geo).Error);
            Directory.CreateDirectory(Path.Combine(world.Folder, "geo/src"));
            File.CreateSymbolicLink(Path.Combine(world.Folder, "geo/src/A.ava"), "/etc/passwd");
            Commit(Path.Combine(world.Folder, "geo"), "v1.2.0");
            Assert.Contains($"error: 'src/A.ava' in '{geo}' 1.2.0 is not an ordinary file.", Ava(world.CreateProgram(UseGeo), "add", geo).Error);
        })),
        ("packages: no code runs when they are installed", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            Write(world.Folder, "home/.gitconfig", $"[core]\n\thooksPath = {world.Folder}/hooks\n[filter \"f\"]\n\tsmudge = touch {world.Folder}/ran\n");
            foreach (var hook in new[] { "reference-transaction", "post-checkout" })
            {
                Write(world.Folder, $"hooks/{hook}", $"#!/bin/sh\ntouch {world.Folder}/ran\n");
                Assert.Equal(0, Run("chmod", ["+x", Path.Combine(world.Folder, $"hooks/{hook}")]).ExitCode);
            }
            Write(world.Folder, "geo/.gitattributes", "*.ava filter=f export-subst\n");
            Write(world.Folder, "geo/src/Id.ava", "namespace Geo; public class Id { } // $Format:%H$");
            Commit(Path.Combine(world.Folder, "geo"), "v1.1.0");
            Check(Ava(world.CreateProgram(UseGeo), "add", geo).ExitCode, 0);
            Assert.True(!File.Exists(Path.Combine(world.Folder, "ran")), "Something ran.");
            var file = Directory.GetFiles(Path.Combine(world.Folder, "home/.ava/packages"), "Id.ava", SearchOption.AllDirectories).Single();
            Assert.Contains("$Format:%H$", File.ReadAllText(file));
        })),
        ("packages: unsafe code and C libraries", () => InWorld(world =>
        {
            var math = world.PublishFile("math", "0.1.0", "\"link\": [\"m\"]", "namespace Math; public class Round { [Import(\"lround\")] static extern long Of(long x); [Import(\"ilogbl\")] static extern int Log(long x); public static bool Links() { unsafe { return Log(1L) != 77 || Of(1L) != 77L; } } }");
            var app = world.CreateProgram("class Program { static int Main() { if (Math.Round.Links()) { return 42; } return 1; } }");
            Check(Ava(app, "add", math), 0, $"Added {math} 0.1.0\n{math} contains unsafe code, which the compiler cannot check.\n", $"Downloading {math} 0.1.0\n");
            Check(Ava(app, "run"), 42);
        })),

        ("packages: only the listed ones can be used", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var map = world.Publish("map", "1.0.0", "using Geo; public class Map { public static int X() => Point.X(); }", (geo, "^1.0"));
            var app = world.CreateProgram(UseGeo, (map, "^1.0"));
            Assert.Contains($"There is no namespace 'Geo'. It is in '{geo}', which is not among the dependencies of this package.", Ava(app, "build").Error);
            Write(app, "src/Program.ava", "class Program { static int Main() => Geo.Point.X(); }");
            Check(Ava(app, "build").ExitCode, 1);
            Write(app, "src/Program.ava", "using Map; class Program { static int Main() => Map.X() + 1; }");
            Check(Ava(app, "run"), 2);
        })),
        ("packages: internal types", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "class Hidden { } public class Point { internal static int X() => 1; }");
            Assert.Contains("'X'", Ava(world.CreateProgram(UseGeo, (geo, "^1.0")), "build").Error);
            Assert.Contains("Unknown type 'Hidden'", Ava(world.CreateProgram("using Geo; class Program { static int Main() { var x = new Hidden(); return 1; } }", (geo, "^1.0")), "build").Error);
        })),
        ("packages: equal names", () => InWorld(world =>
        {
            const string Type = "public class Point { public int V = @; static readonly int s = @; public static int X() => s + new Point().V; public static T Same<T>(T x) => x; }";
            var one = world.PublishFile("one", "1.0.0", "\"kind\": \"library\"", $"namespace Geo; {Type.Replace("@", "10", StringComparison.Ordinal)} public class One {{ public static int F() => Point.Same(Point.X()); }}");
            var two = world.PublishFile("two", "1.0.0", "\"kind\": \"library\"", $"namespace Geo; {Type.Replace("@", "1", StringComparison.Ordinal)} public class Two {{ public static int F() => Point.Same(Point.X()); }}");
            var app = world.CreateProgram("using Geo; class Program { static int Main() => One.F() + Two.F(); }", (one, "^1.0"), (two, "^1.0"));
            Check(Ava(app, "run").ExitCode, 22);
            Write(app, "src/Program.ava", UseGeo);
            Assert.Contains($"'Geo.Point' is in the package '{one}' and in '{two}', so it cannot be used.", Ava(app, "build").Error);
            Write(app, "src/Program.ava", "namespace Geo; class Point { public static int X() => 20; } class Program { static int Main() => Point.X() + One.F() + Two.F(); }");
            Check(Ava(app, "run"), 42);
        })),
        ("packages: with tasks and generics", () => InWorld(world =>
        {
            var work = world.Publish("work", "1.0.0", "public union Two<T> { Both(T a, T b), One(T a) } public class Work { public static async Task<int> Half(int x) { await Task.Delay(1); return x / 2; } public static T First<T>(Two<T> x) => x switch { Both(var a, _) => a, One(var a) => a }; }");
            Check(Ava(world.CreateProgram("using Work; class Program { static async Task<int> Main() => await Work.Half(Work.First(Both(84, 1))); }", (work, "^1.0")), "run").ExitCode, 42);
        })),
        ("packages: in tests", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; } class T { [Test] static void Mine() { } }");
            var app = world.CreateProgram("class Program { static int Main() => 1; }", (geo, "^1.0"));
            Write(app, "tests/T.ava", "using Geo; class Mine { [Test] static void F() => Ava.Testing.Assert.Equal(1, Point.X()); }");
            var result = Ava(app, "test");
            CheckTests((result.ExitCode, result.Output, ""), 0, "PASS Mine.F\n1 of 1 tests passed\n");
        })),

        ("replace: a package", () => InWorld(world =>
        {
            var geo = world.Publish("geo", "1.0.0", "public class Point { public static int X() => 1; }");
            var map = world.Publish("map", "1.0.0", "public class Map { public static int X() => Geo.Point.X(); }", (geo, "^1.0"));
            Write(world.Folder, "mine/ava.jsonc", "{ \"name\": \"mine\", \"version\": \"0.0.1\", \"kind\": \"library\" }");
            Write(world.Folder, "mine/src/P.ava", "namespace Geo; public class Point { public static int X() => 7; }");
            var app = world.CreateProgram("class Program { static int Main() => Map.Map.X(); }", (map, "^1.0"));
            var path = Path.Combine(app, "ava.jsonc");
            var text = File.ReadAllText(path);
            Check(Ava(app, "run").ExitCode, 1);
            File.WriteAllText(path, text[..text.LastIndexOf('}')] + $", \"replace\": {{ \"{geo}\": {{ \"path\": \"../mine\" }} }} }}");
            Check(Ava(app, "run"), 7);
            Check(Ava(app, "restore"), 0, $"{geo}: {world.Folder}/mine\n{map} 1.0.0\n");
            Assert.True(!File.ReadAllText(Path.Combine(app, "ava.lock")).Contains(geo, StringComparison.Ordinal), "The lock file has a replaced package.");
            File.WriteAllText(path, text[..text.LastIndexOf('}')] + ", \"replace\": { \"github.com/a/b\": { \"path\": \"../mine\" } } }");
            Check(Ava(app, "run"), 1, "", $"{path}: error: Nothing uses 'https://github.com/a/b', which 'replace' mentions.\n");
        })),
        ("replace: the core library", () => InWorld(world =>
        {
            CopyCore(world, "mine");
            Write(world.Folder, "mine/src/More.ava", "namespace Ava; public class More { public static int F() => 42; }");
            var app = world.CreateProgram("class Program { static Option<int> F() => Some(More.F()); static async Task<int> Main() { await Task.Delay(1); return F() switch { Some(var x) => x, None => 1 }; } }");
            Write(app, "ava.jsonc", "{ \"name\": \"app\", \"version\": \"0.1.0\", \"replace\": { \"ava/core\": { \"path\": \"../mine\" } } }");
            Check(Ava(app, "run"), 42);
        })),
        ("replace: a project that is the core library", () => InWorld(world =>
        {
            CopyCore(world, "ava/core");
            var core = Path.Combine(world.Folder, "mine");
            Check(Ava(core, "build"), 0, "core: no errors\n");
            Write(core, "tests/T.ava", "namespace Ava; class T { [Test] static async Task F() { await Task.Delay(1); Ava.Testing.Assert.True(Some(1) == Some(1)); } }");
            CheckTests(Ava(core, "test"), 0, "PASS Ava.T.F\n1 of 1 tests passed\n");
        })),
        ("library: needs namespaces", () => InWorld(world =>
        {
            Write(world.Folder, "lib/ava.jsonc", "{ \"name\": \"lib\", \"version\": \"0.1.0\", \"kind\": \"library\" }");
            Write(world.Folder, "lib/src/A.ava", "public class A { }");
            Assert.Contains("The files of a package need a 'namespace'", Ava(Path.Combine(world.Folder, "lib"), "build").Error);
        })),
        ("packages: another version of the standard library", () => InWorld(world =>
        {
            Check(Ava(world.CreateProgram("class Program { static int Main() => 42; }", ("ava/std", $"^{AvaCompiler.Version}")), "run"), 42);
            Check(Ava(world.CreateProgram(UseGeo, ("ava/std", "9.0.0")), "build"), 1, "", $"error: This project needs ava/std 9.0.0, but only {AvaCompiler.Version} is available, which comes with Ava.\n");
            Assert.Contains("needs 'ava/x', but there is no such package", Ava(world.CreateProgram(UseGeo, ("ava/x", "9.0.0")), "build").Error);
            Assert.Contains("The packages of Ava are always available", Ava(world.CreateProgram(UseGeo), "add", "ava/std").Error);
        })),
    ];

    private static (int ExitCode, string Output, string Error) Ava(string project, params string[] arguments) =>
        RunAva(Path.GetFullPath("../home", project), project, arguments);

    private static (string, Action) Same(string expected, params string[] texts) => ($"address: {expected}", () =>
    {
        foreach (var text in texts)
            Assert.Equal(expected, $"{PackageAddress.Parse(text)}");
    });

    private static (string, Action) NoAddress(params string[] texts) => ("address: errors", () =>
    {
        foreach (var text in texts)
            Assert.True(PackageAddress.Parse(text) is null, $"'{text}' was accepted.");
    });

    private static (string, Action) Edits(string name, string before, string after) => ($"add to ava.jsonc: {name}", () =>
        Assert.Equal(after, ProjectEditor.Set(before, PackageAddress.Parse("https://x.org/a")!, "^1.0.0")));

    private static (string, Action) Removes(string name, string before, string after) => ($"remove from ava.jsonc: {name}", () =>
        Assert.Equal(after, ProjectEditor.Remove(before, PackageAddress.Parse("https://x.org/a")!)));

    private static void AssertNotIn(byte[] program, params string[] folders)
    {
        foreach (var folder in folders)
            Assert.True(program.AsSpan().IndexOf(Encoding.UTF8.GetBytes(folder)) < 0, $"The program contains '{folder}'.");
    }

    private static void InWorld(Action<World> body) => InFolder(folder =>
    {
        Directory.CreateDirectory(Path.Combine(folder, "home"));
        body(new World(folder));
    });

    private static void CopyCore(World world, string name)
    {
        Write(world.Folder, "mine/ava.jsonc", $"{{ \"name\": \"{name}\", \"version\": \"1.0.0\", \"kind\": \"library\" }}");
        foreach (var path in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "library/core/src")))
            Write(world.Folder, $"mine/src/{Path.GetFileName(path)}", File.ReadAllText(path));
    }

    private static void Commit(string repository, string tag)
    {
        Git(repository, "add", "-A");
        Git(repository, "commit", "-q", "--allow-empty", "-m", tag);
        Git(repository, "tag", "-f", "-m", tag, tag);
    }

    private static string Git(string folder, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("git", ["-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgSign=false", "-c", "tag.gpgSign=false", .. arguments])
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        startInfo.Environment["GIT_CONFIG_GLOBAL"] = "/dev/null";
        using var process = Process.Start(startInfo)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error.GetAwaiter().GetResult()}");
        return output;
    }

    /// <summary>Gives out the files of a folder, and knows nothing about Git.</summary>
    private sealed class FileServer : IDisposable
    {
        private readonly HttpListener listener;

        public FileServer(string folder)
        {
            // Another program could take a free port before this one uses it.
            for (var attempt = 0; ; attempt++)
            {
                using (var socket = new TcpListener(IPAddress.Loopback, 0))
                {
                    socket.Start();
                    Address = $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}";
                }
                listener = new HttpListener { Prefixes = { $"{Address}/" } };
                try
                {
                    listener.Start();
                    break;
                }
                catch (HttpListenerException) when (attempt < 5)
                {
                    listener.Close();
                }
            }
            _ = Serve(folder);
        }

        public string Address { get; private set; }

        public void Dispose() => listener.Close();

        private async Task Serve(string folder)
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
                var path = Path.Combine(folder, context.Request.Url!.AbsolutePath[1..]);
                if (context.Request.Url.AbsolutePath.StartsWith("/private/", StringComparison.Ordinal))
                {
                    context.Response.StatusCode = 401;
                    context.Response.AddHeader("WWW-Authenticate", "Basic realm=\"test\"");
                }
                else if (File.Exists(path))
                {
                    await context.Response.OutputStream.WriteAsync(await File.ReadAllBytesAsync(path));
                }
                else
                {
                    context.Response.StatusCode = 404;
                }
                context.Response.Close();
            }
        }
    }

    /// <summary>A folder with repositories, projects, and a home folder of its own.</summary>
    private sealed class World(string folder)
    {
        private int programCount;

        public string Folder => folder;

        /// <summary>Publishes a version of a library, whose namespace is its name.</summary>
        /// <returns>The address of the package.</returns>
        public string Publish(string name, string version, string types, params (string Name, string Range)[] dependencies)
        {
            // The imports must come before the namespace's types.
            var space = char.ToUpperInvariant(name[0]) + name[1..];
            return PublishFile(name, version, Describe(dependencies), $"namespace {space}; {types}");
        }

        public string PublishFile(string name, string version, string fields, string source)
        {
            var kind = fields.Contains("\"kind\"", StringComparison.Ordinal) ? "" : "\"kind\": \"library\", ";
            Write(folder, $"{name}/ava.jsonc", $"{{ \"name\": \"{name}\", \"version\": \"{version}\", {kind}{fields} }}");
            Write(folder, $"{name}/src/{name}.ava", source);
            Git(folder, "init", "-q", "-b", "main", name);
            Commit(Path.Combine(folder, name), $"v{version}");
            return $"file://{folder}/{name}";
        }

        public string CreateProgram(string source, params (string Name, string Range)[] dependencies)
        {
            var name = $"app{programCount++}";
            Write(folder, $"{name}/ava.jsonc", $"{{ \"name\": \"{name}\", \"version\": \"0.1.0\", {Describe(dependencies)} }}");
            Write(folder, $"{name}/src/Program.ava", source);
            return Path.Combine(folder, name);
        }

        /// <summary>Deletes the downloaded packages.</summary>
        public void Forget() => Directory.Delete(Path.Combine(folder, "home/.ava"), recursive: true);

        private static string Describe((string Name, string Range)[] dependencies) =>
            $"\"dependencies\": {{ {string.Join(", ", dependencies.Select(item => $"\"{item.Name}\": \"{item.Range}\""))} }}";
    }
}
