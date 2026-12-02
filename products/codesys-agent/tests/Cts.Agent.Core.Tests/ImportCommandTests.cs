using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Cts.Cli;
using Cts.Sync;
using Xunit;

namespace Cts.Agent.Tests
{
    public sealed partial class ImportCommandTests : IDisposable
    {
        static readonly string Fixture = Path.Combine(AppContext.BaseDirectory, "Golden", "ExportFixture");
        readonly string _root = Path.Combine(Path.GetTempPath(), "cts-import-" + Guid.NewGuid().ToString("N"));
        readonly string _peer = Path.Combine(Path.GetTempPath(), "cts-update-peer-" + Guid.NewGuid().ToString("N"));
        readonly string _project = @"C:\projects\demo.project";
        readonly string _stamp = "session:0";

        // The fixture's MAIN program: it has two, and a directory lists its
        // files in an order of the file system's own.
        static string MainFile(string view) => Directory.GetFiles(view, "MAIN.st", SearchOption.AllDirectories).Single();

        public ImportCommandTests()
        {
            Directory.CreateDirectory(_root);
            File.Copy(Path.Combine(Fixture, "cds-text-sync.json"), Path.Combine(_root, "cds-text-sync.json"));
            Git("init -q -b main"); Git("config user.name Test"); Git("config user.email test@example.com");
            Export((method, args) =>
            {
                Assert.Equal("project.export", method);
                File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]));
                return new Dictionary<string, object>();
            });
        }

        // The file changes again after the IDE took its text and before the import
        // records the base: the base keeps what it had, the disk keeps the new edit.
        [Fact]
        public void A_file_changed_while_the_import_runs_keeps_its_base_and_its_edit()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            var baseFile = ExportCommand.Relative(_root, file);
            var before = GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/base:" + baseFile));
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM"));
            var parsed = StViewReader.Read(view).Objects.First(item => Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar)) == file);
            var current = new Dictionary<string, object> { { "declaration", Strip(parsed.Declaration) }, { "implementation", parsed.Implementation } };
            string guid = null;
            var call = ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(parsed.Path);
                if (method == "objects.settext")
                {
                    guid = Convert.ToString(args["guid"]);
                    foreach (var part in new[] { "declaration", "implementation" }) if (args.ContainsKey(part)) current[part] = args[part];
                    File.WriteAllText(file, File.ReadAllText(file).Replace("// disk edit", "// disk edit\n// later edit"));
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { new Dictionary<string, object>(current) { { "guid", guid } } } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            });
            var result = ImportCommand.Execute(call);
            Assert.Equal(new[] { ExportCommand.Relative(view, file) }, (IEnumerable<string>)result["changed_meanwhile"]);
            Assert.Equal(before, GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/base:" + baseFile)));
            Assert.Contains("// later edit", File.ReadAllText(file));
            Assert.DoesNotContain("later edit", Convert.ToString(current["implementation"]) + current["declaration"]);
        }

        // Two new files, and the IDE reads back the text of one: the other stays
        // out of the base, or the next sync would take the IDE's empty object for it.
        // The text answer's one line of it says why.
        [Fact]
        public void A_new_file_the_IDE_did_not_take_stays_out_of_the_base()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(found => found.Path.Last() == "F_Scale");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), "F_Lost.st"), File.ReadAllText(file).Replace("F_Scale", "F_Lost"));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), "F_Good.st"), File.ReadAllText(file).Replace("F_Scale", "F_Good"));
            var texts = new Dictionary<string, Dictionary<string, object>>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(item.Path.Take(item.Path.Length - 1).ToArray());
                if (method == "objects.create") return new Dictionary<string, object> { { "guid", "guid-" + args["name"] } };
                if (method == "objects.settext")
                {
                    if (!Equals(args["guid"], "guid-F_Lost")) texts[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args);
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", texts.Values.ToArray() } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal("F_Lost", ((IEnumerable<object>)result["unapplied_objects"]).Cast<IDictionary<string, object>>().Single()["name"]);
            var details = ImportCommand.Build(result).Details;
            Assert.Equal(new[] { "unapplied F_Lost: the IDE read back another declaration and implementation than the import wrote" },
                details.Where(line => line.StartsWith("unapplied ", StringComparison.Ordinal)));
            Assert.DoesNotContain(details, line => line.Contains("read back", StringComparison.Ordinal) && !line.StartsWith("unapplied ", StringComparison.Ordinal));
            var listed = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base");
            Assert.Contains("F_Good.st", listed);
            Assert.DoesNotContain("F_Lost.st", listed);
        }

        // The disk and the IDE agree on a file the base holds otherwise, and on
        // one only the base still has (a file moved on both sides): an import
        // with nothing to carry gives the base both, so cts build names neither.
        [Fact]
        public void An_import_with_nothing_to_carry_gives_the_base_what_both_sides_agree_on()
        {
            var view = ViewFolder.Of(_root);
            var relative = ExportCommand.Relative(_root, view);
            var task = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var agreed = File.ReadAllText(task);
            var gone = Path.Combine(Path.GetDirectoryName(task), "Gone.xml");
            File.WriteAllText(task, agreed.Replace("</Single>", "</Single><!-- before -->"));
            File.WriteAllText(gone, agreed);
            SyncBase.Record(_root, relative, new List<string>());
            File.WriteAllText(task, agreed);
            File.Delete(gone);
            Assert.Equal(2, SyncBase.Changed(_root, relative, SyncBase.BaseRef).Count);

            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(new string[0]);
                if (method != "project.export") throw new InvalidOperationException("unexpected agent call " + method);
                File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true);
                return new Dictionary<string, object>();
            }));

            Assert.Empty(SyncBase.Changed(_root, relative, SyncBase.BaseRef));
        }

        [Fact]
        public void Carries_an_existing_text_edit_and_moves_only_its_base_file()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            var text = File.ReadAllText(file);
            File.WriteAllText(file, text.Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM"));
            var originalBase = GitRepository.Run(_root, "rev-parse refs/cts/base").Trim();
            IDictionary<string, object> set = null;
            string guid = null;
            IDictionary<string, object> current;
            var parsed = StViewReader.Read(view).Objects.First(item => Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar)) == file);
            current = new Dictionary<string, object>
            {
                { "declaration", Strip(parsed.Declaration) }, { "implementation", parsed.Implementation },
            };
            var call = ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(parsed.Path);
                if (method == "objects.settext")
                {
                    set = new Dictionary<string, object>(args); guid = Convert.ToString(args["guid"]);
                    foreach (var part in new[] { "declaration", "implementation" }) if (args.ContainsKey(part)) current[part] = args[part];
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", new[] { new Dictionary<string, object>(current) { { "guid", guid } } } },
                };
                throw new InvalidOperationException("unexpected agent call " + method);
            });
            var result = ImportCommand.Execute(call);
            Assert.True(set != null, Json.Pretty(result));
            Assert.NotNull(set["guid"]);
            Assert.Single((IList<string>)result["updated_text_objects"]);
            Assert.NotEqual(originalBase, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            Assert.False(File.Exists(StampPath()));
        }

        // A plan the IDE's export gave names the object; one that took the
        // IDE for its base (its journal stamp unchanged) has only the stamp.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void An_edit_made_in_the_IDE_after_the_plan_read_it_is_refused_before_any_write(bool exported)
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM"));
            var parsed = StViewReader.Read(view).Objects.First(item => Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar)) == file);
            _editedMeanwhile = true;
            var calls = new List<string>();
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(parsed.Path);
                if (method == "project.export") return ExportSnapshot(args);
                throw new InvalidOperationException("unexpected agent mutation " + method);
            }, ideStamp: exported ? "another" : null)));
            Assert.Equal("refused", failure.Cause);
            Assert.StartsWith(exported ? "edited in the IDE since cts read it: " + parsed.Path.Last() + ";" : "the project changed in the IDE since cts read it;", failure.Message);
            Assert.Equal(exported ? new[] { "project.export", "project.tree" } : new[] { "project.tree" }, calls);
        }

        [Fact]
        public void ProjectUpdatePullsImportsAndSavesAnOwnersProject()
        {
            var oldXdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(_root, "xdg"));
            var projectId = ProjectInfo.ProjectIdOf(_root);
            ProjectInfo.Record(projectId, _root, "demo", true);
            var view = ViewFolder.Of(_root);
            var viewFolder = Path.GetRelativePath(_root, view).Replace('\\', '/');
            Git("add -f -- " + ProcessArgs.Quote(viewFolder));
            Git("add -A");
            Git("commit -q -m baseline");
            var remote = Path.Combine(_root, "remote.git");
            Git("init --bare -q " + ProcessArgs.Quote(remote));
            Git("remote add origin " + ProcessArgs.Quote(remote));
            Git("push -u origin main");
            var cloned = GitRun.In(_root, "clone -q -b main " + ProcessArgs.Quote(remote) + " " + ProcessArgs.Quote(_peer));
            Assert.NotNull(cloned);
            Assert.Equal(0, cloned.ExitCode);
            Peer("config user.name Test");
            Peer("config user.email test@example.com");
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var remoteFile = Path.Combine(_peer, viewFolder.Replace('/', Path.DirectorySeparatorChar), item.File.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(remoteFile), GitRepository.Run(_root, "ls-files") + "\n" + GitRepository.Run(_peer, "ls-files"));
            File.WriteAllText(remoteFile, File.ReadAllText(remoteFile).Replace("END_PROGRAM", "// team change\nEND_PROGRAM"));
            Peer("commit -q -am team");
            Peer("push origin main");
            var current = new Dictionary<string, object>
            {
                { "declaration", Strip(item.Declaration) }, { "implementation", item.Implementation },
            };
            var writes = 0;
            var saves = 0;
            try
            {
                var command = CliCommands.All.Single(candidate => candidate.Name == "project" && candidate.Sub == "update");
                var options = CliOptions.Parse(new[] { "project", "update" }, null, command);
                var project = new Dictionary<string, object> { { "path", _project }, { "sync_folder", _root } };
                var hello = new Hello(42, new Dictionary<string, object> { { "project", project }, { "ide_stamp", _stamp } });
                var call = new CliCall(command, options, hello, 30, (method, args) => (IDictionary<string, object>)Json.Parse(Json.Serialize(
                    method == "project.status" ? new Dictionary<string, object> { { "plc", new Dictionary<string, object> { { "online", false } } } }
                    : method == "project.permissions" ? new Dictionary<string, object> { { "deny", new List<object>() } }
                    : method == "project.source" ? Marked(Convert.ToString(args["source"]))
                    : method == "project.export" ? ExportSnapshot(args)
                    : method == "objects.export" ? Restamped((IDictionary<string, object>)args["known"])
                    : method == "hello" ? new Dictionary<string, object> { { "ide_stamp", _stamp } }
                    : method == "project.tree" ? Tree(item.Path)
                    : method == "objects.settext" ? SetText(args, current, ref writes)
                    : method == "objects.texts" ? Texts(current, args)
                    : method == "project.save" ? Save(ref saves)
                    : throw new InvalidOperationException("unexpected update agent call " + method))));
                var result = command.Execute(call);
                Assert.True(writes > 0);
                Assert.True(saves == 1, Json.Pretty(result));
                Assert.Equal(true, result["saved"]);
                Assert.NotEqual(((IDictionary<string, object>)result["pulled"])["from"], ((IDictionary<string, object>)result["pulled"])["to"]);
                Assert.Equal("main", ((IDictionary<string, object>)result["to"])["branch"]);
            }
            finally { Environment.SetEnvironmentVariable("XDG_DATA_HOME", oldXdg); }
        }

        // Every command that imports merges from the IDE's and the base's
        // texts: project update once got neither and refused an object the
        // IDE had changed ("cannot identify merge text").
        [Fact]
        public void AComparePlanCarriesTheTextsToMergeWhicheverCommandImports()
        {
            var command = CliCommands.All.Single(candidate => candidate.Name == "project" && candidate.Sub == "update");
            var options = CliOptions.Parse(new[] { "project", "update" }, null, command);
            var project = new Dictionary<string, object> { { "path", _project }, { "sync_folder", _root } };
            var hello = new Hello(42, new Dictionary<string, object> { { "project", project }, { "ide_stamp", _stamp } });
            var call = new CliCall(command, options, hello, 30, (method, args) => (IDictionary<string, object>)Json.Parse(Json.Serialize(
                method == "project.export" ? ExportSnapshot(args)
                : method == "project.permissions" ? new Dictionary<string, object> { { "deny", new List<object>() } }
                : throw new InvalidOperationException("unexpected agent call " + method))));
            var plan = ComparePlanner.TypedPlan(call);
            Assert.NotNull(plan.IdeObjects);
            Assert.NotNull(plan.BaseObjects);
            Assert.All(plan.Records, record => Assert.IsType<CompareRecord>(record));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ProjectUpdateRestoresPublishedProjectAndReopensAColleaguesProject(bool opensTheTrackedFile)
        {
            var oldXdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
            Environment.SetEnvironmentVariable("XDG_DATA_HOME", Path.Combine(_root, "xdg"));
            var projectId = ProjectInfo.ProjectIdOf(_root);
            ProjectInfo.Record(projectId, _root, "demo", false);
            var publishedPath = Path.Combine(_root, "Demo.project");
            var openProject = opensTheTrackedFile ? publishedPath : Path.Combine(Path.GetTempPath(), "cts-colleague-open-" + Guid.NewGuid().ToString("N") + ".project");
            File.WriteAllText(publishedPath, "published project");
            Git("lfs install --local");
            Git("lfs track '*.project'");
            Git("add -A");
            Git("commit -q -m publish");
            File.WriteAllText(openProject, "local project save");
            var publishedCommit = GitRepository.Run(_root, "log -1 --format=%H HEAD -- Demo.project").Trim();
            var remote = Path.Combine(_root, "remote.git");
            Git("init --bare -q " + ProcessArgs.Quote(remote));
            Git("remote add origin " + ProcessArgs.Quote(remote));
            Git("push -u origin main");
            var cloned = GitRun.In(_root, "clone -q -b main " + ProcessArgs.Quote(remote) + " " + ProcessArgs.Quote(_peer));
            Assert.NotNull(cloned);
            Assert.Equal(0, cloned.ExitCode);
            Peer("config user.name Test");
            Peer("config user.email test@example.com");
            var view = ViewFolder.Of(_root);
            var viewFolder = Path.GetRelativePath(_root, view).Replace('\\', '/');
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var remoteFile = Path.Combine(_peer, viewFolder.Replace('/', Path.DirectorySeparatorChar), item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(remoteFile, File.ReadAllText(remoteFile).Replace("END_PROGRAM", "// published branch change\nEND_PROGRAM"));
            Peer("commit -q -am team");
            Peer("push origin main");
            var current = new Dictionary<string, object>
            {
                { "declaration", Strip(item.Declaration) }, { "implementation", item.Implementation },
            };
            var closed = false;
            var opened = false;
            var baseWasPublishViewWhenOpened = false;
            var writes = 0;
            var saves = 0;
            try
            {
                var command = CliCommands.All.Single(candidate => candidate.Name == "project" && candidate.Sub == "update");
                var options = CliOptions.Parse(new[] { "project", "update" }, null, command);
                var project = new Dictionary<string, object> { { "path", openProject }, { "sync_folder", _root } };
                var hello = new Hello(42, new Dictionary<string, object> { { "project", project }, { "ide_stamp", _stamp } });
                var call = new CliCall(command, options, hello, 30, (method, args) => (IDictionary<string, object>)Json.Parse(Json.Serialize(
                    method == "project.status" ? new Dictionary<string, object> { { "plc", new Dictionary<string, object> { { "online", false } } } }
                    : method == "project.source" ? Marked(Convert.ToString(args["source"]))
                    : method == "project.close" ? Close(args, ref closed)
                    : method == "project.open" ? OpenAfterCheckingBase(args, openProject, viewFolder, item.File, publishedCommit, ref opened, ref baseWasPublishViewWhenOpened)
                    : method == "project.permissions" ? new Dictionary<string, object> { { "deny", new List<object>() } }
                    : method == "project.export" ? ExportSnapshot(args)
                    : method == "objects.export" ? Restamped((IDictionary<string, object>)args["known"])
                    : method == "hello" ? new Dictionary<string, object> { { "ide_stamp", _stamp } }
                    : method == "project.tree" ? Tree(item.Path)
                    : method == "objects.settext" ? SetText(args, current, ref writes)
                    : method == "objects.texts" ? Texts(current, args)
                    : method == "project.save" ? Save(ref saves)
                    : throw new InvalidOperationException("unexpected update agent call " + method))));
                var result = command.Execute(call);
                Assert.True(closed);
                Assert.True(opened);
                Assert.True(baseWasPublishViewWhenOpened);
                Assert.Equal("published project", File.ReadAllText(openProject));
                Assert.True(writes > 0);
                Assert.True(saves == 1, Json.Pretty(result));
                SyncBase.CheckBase(_root);
                var baseFile = viewFolder + "/" + item.File;
                Assert.Equal(GitRepository.Run(_root, "show " + ProcessArgs.Quote("HEAD:" + baseFile)),
                    GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/base:" + baseFile)));
                Assert.Equal("Demo.project", result["project_file"]);
                Assert.Equal(publishedCommit, result["published"]);
                Assert.False(result.ContainsKey("pull_error"));
            }
            finally
            {
                Environment.SetEnvironmentVariable("XDG_DATA_HOME", oldXdg);
                if (!opensTheTrackedFile && File.Exists(openProject)) File.Delete(openProject);
            }
        }

        IDictionary<string, object> ExportSnapshot(IDictionary<string, object> args)
        {
            File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true);
            return new Dictionary<string, object>();
        }

        static IDictionary<string, object> SetText(IDictionary<string, object> args, IDictionary<string, object> current, ref int writes)
        {
            writes++;
            foreach (var key in new[] { "declaration", "implementation" }) if (args.ContainsKey(key)) current[key] = args[key];
            return new Dictionary<string, object>();
        }

        static IDictionary<string, object> Save(ref int saves)
        {
            saves++;
            return new Dictionary<string, object>();
        }

        static IDictionary<string, object> Texts(IDictionary<string, object> current, IDictionary<string, object> args)
        {
            var item = new Dictionary<string, object>(current);
            item["guid"] = args.ContainsKey("guid") ? args["guid"]
                : args.ContainsKey("guids") ? ((IEnumerable<object>)args["guids"]).First()
                : "11111111-1111-1111-1111-111111111111";
            return new Dictionary<string, object> { { "objects", new List<object> { item } } };
        }

        static IDictionary<string, object> Close(IDictionary<string, object> args, ref bool closed)
        {
            Assert.Equal(true, args["discard"]);
            closed = true;
            return new Dictionary<string, object>();
        }

        static IDictionary<string, object> Open(IDictionary<string, object> args, string path, ref bool opened)
        {
            Assert.Equal(path, args["path"]);
            Assert.Equal("published project", File.ReadAllText(path));
            opened = true;
            return new Dictionary<string, object>();
        }

        IDictionary<string, object> OpenAfterCheckingBase(IDictionary<string, object> args, string path, string viewFolder,
            string relative, string publishedCommit, ref bool opened, ref bool baseWasPublishView)
        {
            var basePath = viewFolder + "/" + relative;
            baseWasPublishView = GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/base:" + basePath))
                == GitRepository.Run(_root, "show " + ProcessArgs.Quote(publishedCommit + ":" + basePath));
            return Open(args, path, ref opened);
        }

        [Fact]
        public void Dry_run_returns_the_compare_plan_without_writes()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            var text = File.ReadAllText(file);
            File.WriteAllText(file, text.Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM"));
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return ViewTree(view);
                throw new InvalidOperationException("dry run must use the matching IDE stamp");
            }));
            Assert.True(result.ContainsKey("summary"));
            Assert.False(result.ContainsKey("refused"));
            // It reads the IDE tree, as the import would, and writes nothing.
            Assert.Equal(new[] { "project.tree" }, calls);
        }

        [Fact]
        public void Dry_run_meets_the_refusal_the_import_would()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM"));
            // The IDE tree lacks the edited program, so the import has nothing to write it into.
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? Tree(new string[0]) : throw new InvalidOperationException("dry run must not write: " + method)));
            Assert.Equal("cannot identify IDE object for MAIN", result["refused"]);
        }

        [Fact]
        public void A_file_that_does_not_parse_is_named_in_the_refusal()
        {
            var view = ViewFolder.Of(_root);
            File.WriteAllText(Path.Combine(view, "FB_Broken.st"), "FUNCTION_BLOCK FB_Broken\nVAR\nEND_VAR\n");
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? ViewTree(view) : throw new InvalidOperationException("dry run must not write: " + method)));
            Assert.StartsWith("FB_Broken.st: cannot read or parse", Convert.ToString(result["refused"]));
        }

        [Fact]
        public void Dry_run_returns_public_object_dictionaries_without_private_keys()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// typed plan edit\nEND_PROGRAM"));
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? ViewTree(view) : throw new InvalidOperationException("dry run must use the matching IDE stamp")));
            var objects = (IDictionary<string, object>)result["objects"];
            var modified = ((System.Collections.IEnumerable)objects["modified"]).Cast<IDictionary<string, object>>().ToList();
            var record = Assert.Single(modified);
            Assert.DoesNotContain(record.Keys, key => key.StartsWith("_", StringComparison.Ordinal));
            Assert.Equal(".st", Path.GetExtension(Convert.ToString(record["path"])).ToLowerInvariant());
        }

        [Fact]
        public void A_folder_is_on_disk_while_its_directory_is_without_its_container_file()
        {
            var view = ViewFolder.Of(_root);
            var container = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => Directory.GetFiles(Path.GetDirectoryName(path), "*.st").Any());
            File.Delete(container);
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? ViewTree(view) : throw new InvalidOperationException("dry run must use the matching IDE stamp")));
            var summary = (IDictionary<string, object>)result["summary"];
            Assert.Equal(0, Convert.ToInt32(summary["deleted"]));
        }

        // A new device's or application's container file is still the IDE's to
        // write when the objects below it reached disk without it.
        [Fact]
        public void An_application_container_only_the_IDE_has_is_reported_though_its_objects_are_on_disk()
        {
            var view = ViewFolder.Of(_root);
            var container = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var viewRelative = ExportCommand.Relative(_root, view);
            var basePath = (viewRelative == "." ? "" : viewRelative.TrimEnd('/') + "/") + ExportCommand.Relative(view, container);
            File.Delete(container);
            var tracked = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base").Split('\n')
                .Select(path => path.Trim()).Where(path => path.Length > 0 && path != basePath).ToList();
            SyncBase.Record(_root, viewRelative, tracked);
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return ViewTree(view);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, null, "session:changed"));
            var ideChanged = ((System.Collections.IEnumerable)((IDictionary<string, object>)result["objects"])["ide_changed"]).Cast<IDictionary<string, object>>();
            Assert.Contains(ideChanged, record => Convert.ToString(record["path"]).EndsWith("Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
        }

        // The IDE opened a project file saved before the last import: it holds
        // the commit its label names, the folder what came after, and nothing
        // of it is an edit in the IDE.
        [Fact]
        public void A_project_file_older_than_the_folder_is_brought_up_to_date_not_taken_for_IDE_edits()
        {
            var view = ViewFolder.Of(_root);
            var viewRelative = ExportCommand.Relative(_root, view);
            Git("add -A"); Git("commit -q -m saved");
            var saved = GitRepository.Run(_root, "rev-parse HEAD").Trim();
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// later\nEND_PROGRAM"));
            File.WriteAllText(Path.Combine(view, "GVL_Later.st"), "VAR_GLOBAL\n    xLater : BOOL;\nEND_VAR\n");
            Directory.CreateDirectory(Path.Combine(view, "Later"));
            File.WriteAllText(Path.Combine(view, "Later", "GVL_Deeper.st"), "VAR_GLOBAL\n    xDeeper : BOOL;\nEND_VAR\n");
            SyncBase.Record(_root, viewRelative, new List<string>());
            Git("add -A"); Git("commit -q -m imported");
            Func<string, IDictionary<string, object>, IDictionary<string, object>> stale = (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return ViewTree(view);
                throw new InvalidOperationException("unexpected agent call " + method);
            };
            IDictionary<string, object> Objects(IDictionary<string, object> result) => (IDictionary<string, object>)result["objects"];
            IEnumerable<string> Paths(IDictionary<string, object> result, string category) => Objects(result).TryGetValue(category, out var rows)
                ? ((System.Collections.IEnumerable)rows).Cast<IDictionary<string, object>>().Select(row => Convert.ToString(row["path"])) : Enumerable.Empty<string>();

            var unlabelled = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, stale, false, null, "session:reopened"));
            Assert.Contains("GVL_Later.st", Paths(unlabelled, "ide_changed"));

            var call = ImportCall(new[] { "--dry-run" }, stale, false, null, "session:reopened");
            ((IDictionary<string, object>)call.Hello.Data["project"])["source"] = ProjectInfo.Source("main@" + saved.Substring(0, 8), "2026-10-20 09:00");
            var result = ImportCommand.Execute(call);
            Assert.Empty(Paths(result, "ide_changed"));
            Assert.Contains("GVL_Later.st", Paths(result, "added"));
            Assert.Contains("Later/GVL_Deeper.st", Paths(result, "added"));
            Assert.Contains(ExportCommand.Relative(view, file), Paths(result, "modified"));
            Assert.Contains((IEnumerable<string>)result["info"], line => line.StartsWith("The open project file is older than the folder: the IDE holds the text of main@" + saved.Substring(0, 8) + " in 3 file(s)"));
        }

        [Fact]
        public void SyncRefusedOnlineNamesSyncToRepeat()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// edit\nEND_PROGRAM"));
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(SyncCall(null, (method, args) => throw new InvalidOperationException("no project edit while online"), true)));
            Assert.EndsWith("Run `cts disconnect`, then repeat `cts sync`.", failure.Message);
        }

        [Fact]
        public void ImportRefusesOnlineBeforeAnyProjectEdit()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// edit\nEND_PROGRAM"));
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, (method, args) => throw new InvalidOperationException("no project edit while online"), true)));
            Assert.Equal("The IDE is online with the PLC; editing the project while online is not supported. Run `cts disconnect`, then repeat `cts import`.", failure.Message);
            Assert.Equal(1, failure.ExitCode);
        }

        [Fact]
        public void ImportRefusesDeniedWriteBeforeCallingMutationMethods()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// edit\nEND_PROGRAM"));
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, (method, args) => throw new InvalidOperationException("mutation must be refused"), deny: new[] { "sync_import_text" })));
            Assert.Equal("Forbidden by the deny list (deny list includes 'sync_import_text')  See `cts permissions`.", failure.Message);
            Assert.Equal(1, failure.ExitCode);
        }

        [Fact]
        public void DeniedDeleteNamesTheObjectsItWouldDelete()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.Delete(file);
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, (method, args) => throw new InvalidOperationException("mutation must be refused"), deny: new[] { "delete_pou" })));
            Assert.Equal("Forbidden by the deny list (deny list includes 'delete_pou'): it would delete " + Path.GetFileNameWithoutExtension(file) + " from the project; nothing was imported, the other changes neither  See `cts permissions`.", failure.Message);
        }

        [Fact]
        public void SyncRefusesABaseRecordedWithAnotherProjectFile()
        {
            var other = Path.Combine(Path.GetDirectoryName(_project), "older copy.project");
            SyncBase.SaveProject(_root, other);
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            })));
            Assert.StartsWith("the last sync of this folder was with " + other + ", so a merge has no common base", failure.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void ImportRefusesWholePlanBeforeWritingAValidTextEdit()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// edit\nEND_PROGRAM"));
            File.WriteAllText(Path.Combine(view, "unsupported.csv"), "new data");
            var writes = new List<string>();
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                writes.Add(method);
                if (method == "project.tree") return Tree(new[] { "Application" });
                throw new InvalidOperationException("unexpected agent mutation " + method);
            })));
            Assert.Equal("added unsupported.csv: not a changed text list", failure.Message);
            Assert.Equal(new[] { "project.tree" }, writes);
        }

        [Fact]
        public void Replaces_a_changed_native_xml_object_and_reads_it_back()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var content = File.ReadAllText(file).Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>",
                "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>");
            File.WriteAllText(file, content);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            IDictionary<string, object> replace = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(key.Split('/'), file);
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replace);
            Assert.Equal(content, replace["xml"]);
            Assert.Empty((IList<string>)result["to_disk"]);
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
        }

        // The IDE made the object at the file's place again, with a guid of its own
        // (a project's library manager along with a visualization manager): it
        // keeps that guid, so the file takes it and the IDE reads back what it got (#74).
        [Fact]
        public void A_changed_native_object_the_IDE_has_with_another_guid_gives_the_file_that_guid()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var content = File.ReadAllText(file).Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>",
                "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>");
            File.WriteAllText(file, content);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            IDictionary<string, object> replace = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replace);
            Assert.Equal("11111111-1111-1111-1111-111111111111", replace["guid"]);
            Assert.Equal("11111111-1111-1111-1111-111111111111", NativeValue((string)replace["xml"], "Guid"));
            Assert.Equal("11111111-1111-1111-1111-111111111111", NativeValue(File.ReadAllText(file), "Guid"));
            Assert.Equal(NativeValue(content, "ParentGuid"), NativeValue(File.ReadAllText(file), "ParentGuid"));
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
        }

        // Same-named siblings share one IDE path, their files told apart by a
        // __<guid> suffix: the changed one is replaced by its GUID.
        [Fact]
        public void Replaces_a_changed_native_object_by_its_guid_when_a_sibling_has_its_name()
        {
            var view = ViewFolder.Of(_root);
            var task = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var original = File.ReadAllText(task);
            var guid = NativeValue(original, "Guid").Trim();
            var twin = "22222222-2222-2222-2222-222222222222";
            var copy = original.Replace(guid, twin);
            var file = Path.Combine(Path.GetDirectoryName(task), "Task__" + guid.Substring(0, 8) + ".xml");
            File.Move(task, file);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(task), "Task__22222222.xml"), copy);
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            var content = original.Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>",
                "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>");
            File.WriteAllText(file, content);
            var tree = Tree(ExportCommand.Relative(view, Path.GetDirectoryName(task)).Split('/'));
            var parent = tree;
            while (((IList<IDictionary<string, object>>)parent["children"]).Count > 0) parent = ((IList<IDictionary<string, object>>)parent["children"])[0];
            foreach (var sibling in new[] { guid, twin })
                ((IList<IDictionary<string, object>>)parent["children"]).Add(new Dictionary<string, object> { { "name", "Task" }, { "guid", sibling }, { "children", new List<IDictionary<string, object>>() } });
            IDictionary<string, object> replace = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return tree;
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, replace == null ? original : content, copy);
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Equal(guid, Convert.ToString(replace["guid"]), StringComparer.OrdinalIgnoreCase);
            Assert.Equal(content, replace["xml"]);
        }

        // A device's own settings live in its container file, which names the device's path.
        [Fact]
        public void Replaces_a_device_whose_container_file_changed()
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", ".cds-object.xml");
            var before = Path.Combine(_root, "before.xml");
            File.Copy(file, before);
            var content = File.ReadAllText(file).Replace("<Single Name=\"Disable\" Type=\"bool\">False</Single>",
                "<Single Name=\"Disable\" Type=\"bool\">True</Single>");
            File.WriteAllText(file, content);
            IDictionary<string, object> replace = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(new[] { "PLC_Stabur" }, file);
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(replace == null ? before : file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replace);
            Assert.Equal(NativeValue(content, "Guid"), replace["guid"]);
            Assert.Equal(content, replace["xml"]);
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
        }

        // A name the file system cannot hold ("PLC/Stabur") is the file's
        // PLC_Stabur; the IDE's object is found under it all the same.
        [Fact]
        public void Replaces_a_device_whose_name_its_folder_spells_otherwise()
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", ".cds-object.xml");
            var before = Path.Combine(_root, "before.xml");
            File.Copy(file, before);
            var content = File.ReadAllText(file).Replace("<Single Name=\"Disable\" Type=\"bool\">False</Single>",
                "<Single Name=\"Disable\" Type=\"bool\">True</Single>");
            File.WriteAllText(file, content);
            IDictionary<string, object> replace = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(new[] { "PLC/Stabur" });
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(replace == null ? before : file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Equal("11111111-1111-1111-1111-111111111111", replace["guid"]);
        }

        [Fact]
        public void A_library_the_replaced_Library_Manager_could_not_load_is_named()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>",
                "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>"));
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.replace") return new Dictionary<string, object>
                {
                    { "libraries", new List<object> { new Dictionary<string, object> { { "name", "ModbusFB, * (CODESYS)" }, { "error", "not installed" } } } },
                };
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var library = Assert.Single((System.Collections.IEnumerable)result["libraries_not_loaded"]);
            Assert.Equal("ModbusFB, * (CODESYS)", ((IDictionary<string, object>)library)["name"]);
        }

        [Fact]
        public void A_device_of_another_version_on_disk_is_refused_with_change_device()
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", ".cds-object.xml");
            var before = Path.Combine(_root, "before.xml");
            File.Copy(file, before);
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"Version\" Type=\"string\">3.5.16.40</Single>",
                "<Single Name=\"Version\" Type=\"string\">3.5.17.0</Single>"));
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(new[] { "PLC_Stabur" });
                if (method == "objects.export") return NativeReply(before, Convert.ToString(((IList<object>)args["guids"])[0]));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.StartsWith("PLC_Stabur/.cds-object.xml: the device is another type or version on disk; "
                + "cts project change-device --device \"PLC_Stabur\" --type 4096 --id \"10c0 0101\" --version 3.5.17.0 makes",
                Convert.ToString(result["refused"]));
            Assert.Equal(new[] { "project.tree", "objects.export" }, calls);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void A_replaced_screen_CODESYS_stores_its_own_way_landed_unless_the_IDE_kept_it(bool taken)
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            var before = Path.Combine(_root, "before.xml");
            File.Copy(file, before);
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"Value\" Type=\"string\">Start</Single>",
                "<Single Name=\"Value\" Type=\"string\">Run</Single>"));
            // What CODESYS makes of the file: the new label, and a default it adds.
            var stored = Path.Combine(_root, "stored.xml");
            File.WriteAllText(stored, File.ReadAllText(file).Replace("<Single Name=\"Value\" Type=\"string\">VCENTER</Single>",
                "<Single Name=\"Value\" Type=\"string\">TOP</Single>"));
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Visualization";
            var exports = 0;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(key.Split('/'), file);
                if (method == "objects.replace") return new Dictionary<string, object>();
                if (method == "objects.export") return NativeReply(++exports == 1 || !taken ? before : stored, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var unapplied = ((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().ToList();
            Assert.Equal(taken ? 0 : 1, unapplied.Count);
        }

        [Fact]
        public void A_saving_import_saves_when_it_replaced_only_a_native_object()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>",
                "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>"));
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var saves = 0;
            var call = ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.replace") return new Dictionary<string, object>();
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                if (method == "project.save") { saves++; return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            });
            call.Options.Params["save"] = true;
            var result = ImportCommand.Execute(call);
            Assert.Equal(1, saves);
            Assert.Equal(true, result["saved"]);
        }

        // An import that changes Task.xml, its agent's replies past the tree from *reply*.
        CliCall NativeTaskImport(Func<string, IDictionary<string, object>, IDictionary<string, object>> reply)
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>",
                "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>"));
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var call = ImportCall(null, (method, args) =>
                method == "project.tree" ? Tree(key.Split('/'))
                : method == "objects.export" ? NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]))
                : method == "project.export" ? SnapshotReply(args, File.ReadAllText(file))
                : reply(method, args) ?? throw new InvalidOperationException("unexpected agent call " + method));
            call.Options.Params["save"] = true;
            return call;
        }

        [Fact]
        public void An_object_the_agent_refuses_is_named_unapplied_and_the_import_answers()
        {
            var call = NativeTaskImport((method, args) =>
                method == "objects.replace" ? throw new AgentException("ide_error", "the IDE refused the XML") : null);
            var result = ImportCommand.Execute(call);
            var miss = ((IEnumerable<object>)result["unapplied_objects"]).Cast<IDictionary<string, object>>().Single();
            Assert.Equal("the IDE refused the XML", miss["error"]);
        }

        [Fact]
        public void A_save_the_agent_refuses_is_named_and_the_import_answers()
        {
            var call = NativeTaskImport((method, args) =>
                method == "objects.replace" ? new Dictionary<string, object>()
                : method == "project.save" ? throw new AgentException("ide_error", "the project file is read-only") : null);
            var result = ImportCommand.Execute(call);
            Assert.Equal("the project file is read-only", result["save_error"]);
            Assert.False(result.ContainsKey("saved") && Equals(result["saved"], true));
        }

        [Fact]
        public void An_export_reply_that_stops_at_its_budget_is_asked_again_for_the_rest()
        {
            var asked = new List<string>();
            var call = ImportCall(null, (method, args) =>
            {
                Assert.Equal("objects.export", method);
                var guids = ((IList<object>)args["guids"]).Select(Convert.ToString).ToList();
                asked.Add(string.Join(",", guids));
                var reply = new Dictionary<string, object> { { "objects", new List<object> { new Dictionary<string, object> { { "guid", guids[0] }, { "meta", "m" }, { "object", "o" } } } } };
                if (guids.Count > 1) reply["rest"] = guids.Skip(1).Cast<object>().ToList();
                return reply;
            });
            var exported = ImportCommand.ExportedObjects(call, new[] { "a", "b", "c" });
            Assert.Equal(new[] { "a", "b", "c" }, exported.Select(item => Convert.ToString(item["guid"])));
            Assert.Equal(new[] { "a,b,c", "b,c", "c" }, asked);
        }

        [Fact]
        public void An_export_reply_that_exports_nothing_and_names_it_all_rest_is_refused()
        {
            var call = ImportCall(null, (method, args) => new Dictionary<string, object> { { "objects", new List<object>() }, { "rest", args["guids"] } });
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.ExportedObjects(call, new[] { "a", "b" }));
            Assert.Equal("bad_reply", failure.Cause);
        }

        [Theory]
        [InlineData("timeout")]
        [InlineData("transport")]
        public void A_call_whose_outcome_is_unknown_ends_the_import(string code)
        {
            var call = NativeTaskImport((method, args) =>
                method == "objects.replace" ? throw new AgentException(code, "no reply") : null);
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(call));
            Assert.False(failure.Declined);
            Assert.Contains("outcome unknown", failure.Cause);
            Assert.Equal("cts compare", failure.Next);
            Assert.Contains("stopped part way", failure.Note);
        }

        [Fact]
        public void Carries_changed_native_meta_properties_from_the_ide_export()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"SizeX\" Type=\"int\">1024</Single>",
                "<Single Name=\"SizeX\" Type=\"int\">1280</Single>"));
            Assert.Contains("<Single Name=\"SizeX\" Type=\"int\">1280</Single>", File.ReadAllText(file));
            var baseline = Path.Combine(Fixture, "expected", "PLC_Stabur", "Plc Logic", "Application", "Visualization.xml");
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Visualization";
            IDictionary<string, object> replaced = null;
            var calls = new List<string>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.export") return NativeReply(calls.Count == 2 ? baseline : file,
                    Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "objects.replace") { replaced = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replaced);
            Assert.Equal(new[] { "project.tree", "objects.export", "objects.replace", "objects.export", "project.export" }, calls);
            Assert.Contains("477d844b-9b2a-407e-90a4-d36fd6dde2fc", (IList<string>)replaced["properties"]);
        }

        // Every import of a visualization raises its UniqueIdGenerator in the IDE:
        // the file it came from stays as it is, as cts export leaves it (#74).
        [Fact]
        public void Leaves_a_native_file_the_ide_differs_from_only_in_its_bookkeeping()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, File.ReadAllText(file).Replace("<Single Name=\"SizeX\" Type=\"int\">1024</Single>",
                "<Single Name=\"SizeX\" Type=\"int\">1280</Single>"));
            var written = File.ReadAllText(file);
            var raised = Regex.Replace(written, "(Name=\"UniqueIdGenerator\" Type=\"string\">)(\\d+)", match => match.Groups[1].Value + (int.Parse(match.Groups[2].Value) + 6));
            Assert.NotEqual(written, raised);
            var baseline = Path.Combine(Fixture, "expected", "PLC_Stabur", "Plc Logic", "Application", "Visualization.xml");
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Visualization";
            var tree = Tree(key.Split('/'), file);
            var calls = new List<string>();
            var exported = false;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return tree;
                if (method == "objects.export") return NativeReply(calls.Count == 2 ? baseline : file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "objects.replace") return new Dictionary<string, object>();
                if (method == "project.export")
                {
                    exported = ((IEnumerable<string>)args["guids"]).Contains(NativeValue(written, "Guid"));
                    return SnapshotReply(args, raised);
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Contains("objects.replace", calls);
            Assert.True(exported);
            Assert.Equal(written, File.ReadAllText(file));
            Assert.False(result.ContainsKey("to_disk") && ((IList<string>)result["to_disk"]).Any(path => path.EndsWith("/Visualization.xml", StringComparison.Ordinal)));
        }

        [Fact]
        public void Carries_an_edit_of_a_member_file_beside_a_graphical_pou()
        {
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"), LoadOptions.PreserveWhitespace);
            var valve = document.Descendants(document.Root.Name.Namespace + "Single").Single(entry => entry.Elements().FirstOrDefault(element => (string)element.Attribute("Name") == "MetaObject")
                ?.Elements().FirstOrDefault(element => (string)element.Attribute("Name") == "Guid")?.Value.Trim().Trim('{', '}') == "52d091fb-dc8a-40db-9a29-3cf23964be01");
            valve.Elements().First(element => (string)element.Attribute("Name") == "Object").Elements().First(element => (string)element.Attribute("Name") == "Implementation")
                .ReplaceNodes(new XElement(document.Root.Name.Namespace + "List", new XAttribute("Name", "NetworkList")));
            var graphical = Path.Combine(_root, "graphical.xml");
            document.Save(graphical, SaveOptions.DisableFormatting);
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(graphical, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "FB_Valve.A_Reset.xml", SearchOption.AllDirectories).Single();
            var baseline = Path.Combine(_root, "a-reset-base.xml");
            File.Copy(file, baseline);
            File.WriteAllText(file, File.ReadAllText(file).Replace("Name=\"TextBlobForSerialisation\" Type=\"string\">", "Name=\"TextBlobForSerialisation\" Type=\"string\">// disk edit\n"));
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/FB_Valve/A_Reset";
            IDictionary<string, object> replaced = null;
            var calls = new List<string>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.export") return NativeReply(calls.Count == 2 ? baseline : file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "objects.replace") { replaced = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replaced);
            Assert.Contains("// disk edit", Convert.ToString(replaced["xml"]));
        }

        [Fact]
        public void A_native_both_sides_changed_in_different_elements_is_merged()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var original = File.ReadAllText(file);
            var priority = Regex.Match(original, "<Single Name=\"Priority\" Type=\"string\">[^<]*</Single>").Value;
            File.WriteAllText(file, original.Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>", "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>"));
            var ideSnapshot = Path.Combine(_root, "ide-edit.xml");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var taskMeta = document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Task"));
            taskMeta.Parent.Descendants().First(element => (string)element.Attribute("Name") == "Priority").Value = "7";
            document.Save(ideSnapshot);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            IDictionary<string, object> replace = null;
            var exports = 0;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export" && exports++ == 0) { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                if (method == "project.tree") return Tree(key.Split('/'), file);
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            var merged = original.Replace("<Single Name=\"AllowEmpty\" Type=\"bool\">False</Single>", "<Single Name=\"AllowEmpty\" Type=\"bool\">True</Single>")
                .Replace(priority, "<Single Name=\"Priority\" Type=\"string\">7</Single>");
            Assert.NotNull(replace);
            Assert.Equal(merged, replace["xml"]);
            Assert.Equal(merged, File.ReadAllText(file));
            Assert.Contains("Task", ((IEnumerable<string>)result["merged"]));
        }

        [Fact]
        public void Force_puts_the_disk_native_back_over_an_IDE_only_change()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var ideSnapshot = Path.Combine(_root, "ide-only.xml");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var taskMeta = document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Task"));
            taskMeta.Parent.Descendants().First(element => (string)element.Attribute("Name") == "Priority").Value = "2";
            document.Save(ideSnapshot);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            IDictionary<string, object> replace = null;
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.export") { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.replace") { replace = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.NotNull(replace);
            Assert.Equal(File.ReadAllText(file), replace["xml"]);
            Assert.Contains("overwrote-ide " + ExportCommand.Relative(view, file), ImportCommand.Build(result).Details);
        }

        [Fact]
        public void Imports_a_copied_native_xml_file_and_places_its_new_guids()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var sourceText = File.ReadAllText(source);
            var file = Path.Combine(Path.GetDirectoryName(source), "TaskCopy.xml");
            File.WriteAllText(file, sourceText.Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>",
                "<Single Name=\"Name\" Type=\"string\">TaskCopy</Single>"));
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(file));
            IDictionary<string, object> imported = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(parent.Split('/'));
                if (method == "objects.import")
                {
                    imported = new Dictionary<string, object>(args);
                    return new Dictionary<string, object> { { "guid", "22222222-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(imported);
            Assert.Equal("TaskCopy", NativeValue(File.ReadAllText(file), "Name"));
            Assert.Equal("22222222-2222-2222-2222-222222222222", NativeValue(File.ReadAllText(file), "Guid"));
            Assert.Equal("11111111-1111-1111-1111-111111111111", NativeValue(File.ReadAllText(file), "ParentGuid"));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        [Fact]
        public void A_new_native_object_lands_with_the_defaults_CODESYS_adds_and_its_file_takes_them()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var file = Path.Combine(Path.GetDirectoryName(source), "TaskCopy.xml");
            const string name = "<Single Name=\"Name\" Type=\"string\">TaskCopy</Single>";
            File.WriteAllText(file, File.ReadAllText(source).Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>", name));
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(file));
            var ideFile = Path.Combine(_root, "ide-form.xml");
            string IdeForm()
            {
                File.WriteAllText(ideFile, File.ReadAllText(file).Replace(name, name + "<Single Name=\"Added\" Type=\"int\">0</Single>"));
                return ideFile;
            }
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(parent.Split('/'));
                if (method == "objects.import") return new Dictionary<string, object> { { "guid", "22222222-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                if (method == "objects.export") return NativeReply(IdeForm(), Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(IdeForm()));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
            Assert.Equal("0", NativeValue(File.ReadAllText(file), "Added"));
        }

        // The view's top is the project root, and so is POUs/ for the kinds
        // export writes there: neither becomes a folder.
        [Fact]
        public void A_new_native_object_at_the_view_top_or_a_project_level_one_in_POUs_goes_to_the_root()
        {
            var view = ViewFolder.Of(_root);
            string Copy(string source, string name, string directory)
            {
                var file = Path.Combine(directory, name + ".xml");
                var text = File.ReadAllText(source);
                var old = NativeValue(text, "Name");
                File.WriteAllText(file, text.Replace("<Single Name=\"Name\" Type=\"string\">" + old + "</Single>", "<Single Name=\"Name\" Type=\"string\">" + name + "</Single>"));
                return file;
            }
            var manager = Copy(Path.Combine(view, "POUs", "Library Manager.xml"), "Second Manager", Path.Combine(view, "POUs"));
            var visu = Copy(Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single(), "TopVisu", view);
            var imports = new List<IDictionary<string, object>>();
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(new string[0]);
                if (method == "objects.import")
                {
                    imports.Add(new Dictionary<string, object>(args));
                    return new Dictionary<string, object> { { "guid", "2222222" + imports.Count + "-2222-2222-2222-222222222222" }, { "parent_guid", "00000000-0000-0000-0000-000000000000" } };
                }
                if (method == "objects.export") return NativeReply(imports.Count == 1 ? manager : visu, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(manager), File.ReadAllText(visu));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.DoesNotContain("objects.create", calls);
            Assert.Equal(2, imports.Count);
            Assert.All(imports, args => { Assert.Equal(true, args["root"]); Assert.False(args.ContainsKey("parent_guid")); });
            Assert.Equal("00000000-0000-0000-0000-000000000000", NativeValue(File.ReadAllText(manager), "ParentGuid"));
        }

        [Fact]
        public void Creates_missing_folders_before_importing_a_native_xml_file()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            var directory = Path.Combine(Path.GetDirectoryName(source), "Visus_Live");
            Directory.CreateDirectory(directory);
            var content = File.ReadAllText(source).Replace("<Single Name=\"Name\" Type=\"string\">Visualization</Single>",
                "<Single Name=\"Name\" Type=\"string\">Visu_Live</Single>");
            var file = Path.Combine(directory, "Visu_Live.xml");
            File.WriteAllText(file, content);
            var parentKey = ExportCommand.Relative(view, Path.GetDirectoryName(source));
            string ide = null;
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(parentKey.Split('/'));
                if (method == "objects.create") return new Dictionary<string, object> { { "guid", "folder-guid" } };
                if (method == "objects.import") return new Dictionary<string, object> { { "guid", "native-guid" }, { "parent_guid", "folder-guid" } };
                if (method == "objects.export") return NativeReply(file, "native-guid");
                if (method == "project.export")
                {
                    var placed = File.ReadAllText(file);
                    ide = Regex.Replace(placed, @"<Single Name=""ParentSVNodeGuid"" Type=""System.Guid"">[^<]*</Single>",
                        "<Single Name=\"ParentSVNodeGuid\" Type=\"System.Guid\">folder-guid</Single>")
                        .Replace("<Single Type=\"string\">Application</Single>\n", "<Single Type=\"string\">Application</Single>\n        <Single Type=\"string\">Visus_Live</Single>\n");
                    Assert.NotEqual(placed, ide);
                    return SnapshotReply(args, ide);
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(new[] { "project.tree", "objects.create", "objects.import", "objects.export", "project.export" }, calls);
            // The IDE places the new object in its folder: the file takes the IDE's place for it.
            Assert.Equal(ide, File.ReadAllText(file));
            Assert.Equal(new[] { ExportCommand.Relative(view, file) }, (IList<string>)result["to_disk"]);
        }

        // A new directory whose .cds-object.xml is an object of its own (a Trend
        // Recording Manager) is imported as that object, before what lies in it.
        [Fact]
        public void A_new_native_container_is_imported_before_the_objects_in_its_folder()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            string Named(string name) => File.ReadAllText(source).Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>",
                "<Single Name=\"Name\" Type=\"string\">" + name + "</Single>");
            var directory = Path.Combine(Path.GetDirectoryName(source), "Manager");
            Directory.CreateDirectory(directory);
            var container = Path.Combine(directory, ".cds-object.xml");
            File.WriteAllText(container, Named("Manager"));
            var child = Path.Combine(directory, "Recording.xml");
            File.WriteAllText(child, Named("Recording"));
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(source));
            var imports = new List<IDictionary<string, object>>();
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(parent.Split('/'));
                if (method == "objects.import")
                {
                    imports.Add(new Dictionary<string, object>(args));
                    return new Dictionary<string, object> { { "guid", "2222222" + imports.Count + "-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                }
                if (method == "objects.export")
                    return new Dictionary<string, object> { { "objects", ((IList<object>)args["guids"]).Select(Convert.ToString)
                        .SelectMany(guid => (IList<object>)NativeReply(guid.StartsWith("22222221") ? container : child, guid)["objects"]).ToList() } };
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(container), File.ReadAllText(child));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.DoesNotContain("objects.create", calls);
            Assert.Equal(2, imports.Count);
            Assert.Contains("<Single Name=\"Name\" Type=\"string\">Manager</Single>", Convert.ToString(imports[0]["xml"]));
            Assert.Equal("22222221-2222-2222-2222-222222222222", imports[1]["parent_guid"]);
            Assert.Equal("Manager", NativeValue(File.ReadAllText(container), "Name"));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        // A text object in a new container's folder (a GVL in a new
        // application) is created below it in the same import.
        [Fact]
        public void A_text_object_in_a_new_native_container_is_created_in_the_same_import()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var directory = Path.Combine(Path.GetDirectoryName(source), "Manager");
            Directory.CreateDirectory(directory);
            var container = Path.Combine(directory, ".cds-object.xml");
            File.WriteAllText(container, File.ReadAllText(source).Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>",
                "<Single Name=\"Name\" Type=\"string\">Manager</Single>"));
            File.WriteAllText(Path.Combine(directory, "GVL_New.st"), "VAR_GLOBAL\n\tnNew : INT;\nEND_VAR\n");
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(source));
            var calls = new List<string>();
            IDictionary<string, object> created = null;
            var texts = new Dictionary<string, Dictionary<string, object>>();
            var dry = ImportCommand.Build(ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? Tree(parent.Split('/')) : throw new InvalidOperationException("dry run must not write: " + method))));
            Assert.False(dry.Details.Any(detail => detail.StartsWith("would be refused", StringComparison.Ordinal)), string.Join("\n", dry.Details));
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(parent.Split('/'));
                if (method == "objects.import") return new Dictionary<string, object> { { "guid", "22222221-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                if (method == "objects.create") { created = new Dictionary<string, object>(args); return new Dictionary<string, object> { { "guid", "33333333-3333-3333-3333-333333333333" } }; }
                if (method == "objects.settext") { texts[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", texts.Values.ToArray() } };
                if (method == "objects.export") return NativeReply(container, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(container));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(calls.IndexOf("objects.import") < calls.IndexOf("objects.create"), string.Join(",", calls));
            Assert.Equal("gvl", created["kind"]);
            Assert.Equal("GVL_New", created["name"]);
            Assert.Equal("22222221-2222-2222-2222-222222222222", created["parent_guid"]);
        }

        // The IDE makes some objects along with another (a Trend Recording
        // Manager its task): the file of one the import finds made replaces it.
        [Fact]
        public void A_new_native_object_the_IDE_made_meanwhile_takes_its_file()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var file = Path.Combine(Path.GetDirectoryName(source), "Made.xml");
            File.WriteAllText(file, File.ReadAllText(source).Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>",
                "<Single Name=\"Name\" Type=\"string\">Made</Single>"));
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(source)).Split('/');
            var trees = 0;
            IDictionary<string, object> replaced = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(++trees == 1 ? parent : parent.Concat(new[] { "Made" }).ToArray());
                if (method == "objects.import") throw new AgentException("bad_params", "An object with the name 'Made' already exists");
                if (method == "objects.replace") { replaced = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                // What the IDE made is not the file until the file replaces it.
                if (method == "objects.export") return NativeReply(replaced == null ? source : file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replaced);
            Assert.Equal("11111111-1111-1111-1111-111111111111", replaced["guid"]);
            Assert.Equal("11111111-1111-1111-1111-111111111111", NativeValue(File.ReadAllText(file), "Guid"));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        // A visualization manager's style image pool the IDE makes along with it
        // is the file already, and the IDE refuses a write to it: none is made (#74).
        [Fact]
        public void A_new_native_object_the_IDE_made_meanwhile_as_its_file_has_it_is_not_written()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var file = Path.Combine(Path.GetDirectoryName(source), "Made.xml");
            File.WriteAllText(file, File.ReadAllText(source).Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>",
                "<Single Name=\"Name\" Type=\"string\">Made</Single>"));
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(source)).Split('/');
            var trees = 0;
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(++trees == 1 ? parent : parent.Concat(new[] { "Made" }).ToArray());
                if (method == "objects.import") throw new AgentException("bad_params", "An object with the name 'Made' already exists");
                if (method == "objects.replace") throw new AgentException("bad_params", "No modification of styles imagepool");
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.DoesNotContain("objects.replace", calls);
            Assert.Equal("11111111-1111-1111-1111-111111111111", NativeValue(File.ReadAllText(file), "Guid"));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
            Assert.False(result.ContainsKey("partial") && (bool)result["partial"], Json.Pretty(result));
        }

        // The IDE makes a project's text list and library manager along with its
        // visualization manager: the file of one at the project root keeps its
        // empty parent, so the IDE reads back what it was given (#74).
        [Fact]
        public void A_new_project_level_object_the_IDE_made_meanwhile_keeps_its_empty_parent()
        {
            var view = ViewFolder.Of(_root);
            var source = Path.Combine(view, "POUs", "GlobalTextList.xml");
            var file = Path.Combine(view, "POUs", "Made.xml");
            var text = File.ReadAllText(source);
            File.WriteAllText(file, text.Replace("<Single Name=\"Name\" Type=\"string\">GlobalTextList</Single>", "<Single Name=\"Name\" Type=\"string\">Made</Single>")
                .Replace(NativeValue(text, "Guid"), "22222222-2222-2222-2222-222222222222"));
            Assert.Equal("00000000-0000-0000-0000-000000000000", NativeValue(File.ReadAllText(file), "ParentGuid"));
            var trees = 0;
            IDictionary<string, object> replaced = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree")
                {
                    var tree = Tree(new string[0]);
                    if (++trees > 1) ((IList<IDictionary<string, object>>)tree["children"]).Add(new Dictionary<string, object>
                        { { "name", "Made" }, { "guid", "11111111-1111-1111-1111-111111111111" }, { "type", NativeValue(text, "TypeGuid") }, { "children", new List<IDictionary<string, object>>() } });
                    return tree;
                }
                if (method == "objects.import") throw new AgentException("bad_params", "An object with the name 'Made' already exists");
                if (method == "objects.replace") { replaced = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(replaced == null ? source : file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(replaced);
            Assert.Equal("11111111-1111-1111-1111-111111111111", NativeValue(File.ReadAllText(file), "Guid"));
            Assert.Equal("00000000-0000-0000-0000-000000000000", NativeValue(File.ReadAllText(file), "ParentGuid"));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        // The IDE makes a Trend Recording with its own storage interval; the
        // file replaces it right after, so the interval is the file's.
        [Fact]
        public void A_new_trend_recording_is_replaced_by_its_file_after_the_import()
        {
            var view = ViewFolder.Of(_root);
            var source = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var file = Path.Combine(Path.GetDirectoryName(source), "Trend.xml");
            var task = File.ReadAllText(source);
            File.WriteAllText(file, task.Replace("<Single Name=\"Name\" Type=\"string\">Task</Single>", "<Single Name=\"Name\" Type=\"string\">Trend</Single>")
                .Replace(NativeValue(task, "TypeGuid"), "abf325da-edef-4010-9b49-0de4ec1bb653"));
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(source)).Split('/');
            var calls = new List<string>();
            IDictionary<string, object> replaced = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(parent);
                if (method == "objects.import") return new Dictionary<string, object> { { "guid", "22222222-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                if (method == "objects.replace") { replaced = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(calls.IndexOf("objects.import") + 1, calls.IndexOf("objects.replace"));
            Assert.Equal("22222222-2222-2222-2222-222222222222", replaced["guid"]);
            Assert.Equal("22222222-2222-2222-2222-222222222222", NativeValue(Convert.ToString(replaced["xml"]), "Guid"));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        [Fact]
        public void Deletes_a_removed_native_xml_object()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            File.Delete(file);
            string deletedGuid = null;
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(key.Split('/'));
                if (method == "objects.delete") { deletedGuid = Convert.ToString(args["guid"]); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal("11111111-1111-1111-1111-111111111111", deletedGuid);
        }

        [Fact]
        public void Deletes_a_text_list_whose_xml_and_csv_are_gone()
        {
            var view = ViewFolder.Of(_root);
            File.Delete(Path.Combine(view, "POUs", "GlobalTextList.xml"));
            File.Delete(Path.Combine(view, "POUs", "GlobalTextList.csv"));
            string deletedGuid = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "objects.delete") { deletedGuid = Convert.ToString(args["guid"]); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal("11111111-1111-1111-1111-111111111111", deletedGuid);
            Assert.False(result.ContainsKey("refused"), Json.Serialize(result));
        }

        [Fact]
        public void Deletes_a_task_with_task_call_children()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            File.Delete(file);
            string deletedGuid = null;
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree")
                {
                    var tree = Tree(key.Split('/'));
                    var task = tree;
                    foreach (var part in key.Split('/')) task = ((IList<IDictionary<string, object>>)task["children"]).Single();
                    ((IList<IDictionary<string, object>>)task["children"]).Add(new Dictionary<string, object>
                    {
                        { "name", "MAIN" }, { "guid", "call-guid" }, { "type", "413e2a7d-adb1-4d2c-be29-6ae6e4fab820" },
                        { "children", new List<IDictionary<string, object>>() },
                    });
                    return tree;
                }
                if (method == "objects.delete") { deletedGuid = Convert.ToString(args["guid"]); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal("11111111-1111-1111-1111-111111111111", deletedGuid);
        }

        [Fact]
        public void Writes_a_changed_text_default_with_setfield()
        {
            var file = TextListFile();
            File.WriteAllText(file, "TextID,TextDefault\n212,Begin\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n");
            var state = TextListFields();
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return TextListTree();
                if (method == "project.export") return SnapshotReply(args, TextListEntry(Convert.ToString(((IList<object>)args["guids"])[0]), state));
                if (method == "objects.fields") return TextListReply(state);
                if (method == "objects.setfield")
                {
                    var match = Regex.Match(Convert.ToString(args["path"]), @"TextList\[(\d+)\]\.TextDefault");
                    ((IDictionary<string, object>)((IList<object>)state["TextList"])[int.Parse(match.Groups[1].Value)])["TextDefault"] = args["value"];
                    return new Dictionary<string, object>();
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Contains("objects.setfield", calls);
            Assert.Equal(new[] { "GlobalTextList" }, (IList<string>)result["updated_field_objects"]);
            Assert.Contains("212,Begin", File.ReadAllText(file));
            // The rows live in the .csv: the .xml the IDE's export rewrites has none.
            Assert.DoesNotContain("TextDefault", File.ReadAllText(Path.ChangeExtension(file, ".xml")));
        }

        [Fact]
        public void Adds_a_text_list_row_with_listadd()
        {
            var file = TextListFile();
            File.WriteAllText(file, "TextID,TextDefault\n212,Start\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n1000,New row\n");
            var state = TextListFields();
            var insertedAt = -1;
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "project.export") return SnapshotReply(args, TextListEntry(Convert.ToString(((IList<object>)args["guids"])[0]), state));
                if (method == "objects.fields") return TextListReply(state);
                if (method == "objects.listadd")
                {
                    insertedAt = Convert.ToInt32(args["at"]);
                    ((IList<object>)state["TextList"]).Insert(insertedAt, new Dictionary<string, object>((IDictionary<string, object>)args["fields"]));
                    return new Dictionary<string, object>();
                }
                if (method == "objects.setfield") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(3, insertedAt);
        }

        [Fact]
        public void Force_gives_the_IDE_the_rows_of_a_text_list_only_the_IDE_changed()
        {
            // The IDE reopened a project file saved before the import that brought the rows.
            var file = TextListFile();
            var view = ViewFolder.Of(_root);
            // The project holds the text list alone, as the IDE's export below does.
            foreach (var other in Directory.GetFiles(view, "*", SearchOption.AllDirectories).Where(path => !path.Contains("GlobalTextList"))) File.Delete(other);
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            SyncBase.SaveStamp(StampPath(), _project, _stamp, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var disk = File.ReadAllText(file);
            var state = TextListFields();
            ((IList<object>)state["TextList"]).Clear();
            const string listGuid = "b5430773-3042-47d6-a6d3-28650a6ce532";
            var tree = TextListTree();
            ((IList<IDictionary<string, object>>)tree["children"])[0]["guid"] = listGuid;
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.tree") return tree;
                if (method == "project.export") return SnapshotReply(args, TextListEntry(args.ContainsKey("guids") ? Convert.ToString(((IList<object>)args["guids"])[0]) : listGuid, state));
                if (method == "objects.export")
                {
                    var guid = Convert.ToString(((IList<object>)args["guids"])[0]);
                    var entry = XDocument.Parse(TextListEntry(guid, state), LoadOptions.PreserveWhitespace);
                    return new Dictionary<string, object> { { "objects", new List<object> { new Dictionary<string, object>
                        { { "guid", guid }, { "meta", AgentExportMember.Of(entry, "MetaObject") }, { "object", AgentExportMember.Of(entry, "Object") } } } } };
                }
                if (method == "objects.fields") return TextListReply(state);
                if (method == "objects.listadd")
                {
                    ((IList<object>)state["TextList"]).Insert(Convert.ToInt32(args["at"]), new Dictionary<string, object>((IDictionary<string, object>)args["fields"]));
                    return new Dictionary<string, object>();
                }
                if (method == "objects.setfield") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(new[] { "212", "705", "978" }, ((IList<object>)state["TextList"]).Select(row => Convert.ToString(((IDictionary<string, object>)row)["TextID"])));
            Assert.Equal(new[] { "GlobalTextList" }, (IList<string>)result["updated_field_objects"]);
            Assert.Equal(disk, File.ReadAllText(file));
        }

        [Fact]
        public void A_text_list_row_new_in_the_middle_of_the_file_goes_to_the_end_of_the_IDEs_list()
        {
            var file = TextListFile();
            File.WriteAllText(file, "TextID,TextDefault\n212,Start\n300,New row\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n");
            var state = TextListFields();
            var insertedAt = -1;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "project.export") return SnapshotReply(args, TextListEntry(Convert.ToString(((IList<object>)args["guids"])[0]), state));
                if (method == "objects.fields") return TextListReply(state);
                if (method == "objects.listadd")
                {
                    insertedAt = Convert.ToInt32(args["at"]);
                    ((IList<object>)state["TextList"]).Insert(insertedAt, new Dictionary<string, object>((IDictionary<string, object>)args["fields"]));
                    return new Dictionary<string, object>();
                }
                if (method == "objects.setfield") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(3, insertedAt);
            Assert.Equal(new[] { "GlobalTextList" }, (IList<string>)result["updated_field_objects"]);
        }

        [Fact]
        public void Adds_no_text_list_row_the_IDE_already_got_from_the_same_import()
        {
            var file = TextListFile();
            File.WriteAllText(file, "TextID,TextDefault\n212,Start\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n1000,New row\n");
            var state = TextListFields();
            var reads = 0;
            var added = 0;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "project.export") return SnapshotReply(args, TextListEntry(Convert.ToString(((IList<object>)args["guids"])[0]), state));
                if (method == "objects.fields")
                {
                    // After the plan the row arrives the way the object's .xml would bring it.
                    if (++reads == 2) ((IList<object>)state["TextList"]).Insert(3, new Dictionary<string, object> { { "TextID", "1000" }, { "TextDefault", "New row" } });
                    return TextListReply(state);
                }
                if (method == "objects.listadd") added++;
                if (method == "objects.listadd" || method == "objects.setfield") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(0, added);
            Assert.Equal(new[] { "GlobalTextList" }, (IList<string>)result["updated_field_objects"]);
            Assert.Equal(1, ((IList<object>)state["TextList"]).Count(row => Equals(((IDictionary<string, object>)row)["TextID"], "1000")));
        }

        [Fact]
        public void Removes_a_text_list_row_with_listremove()
        {
            var file = TextListFile();
            File.WriteAllText(file, "TextID,TextDefault\n212,Start\n978,This is stabur Runtime under arm VM\n");
            var state = TextListFields();
            var removed = -1;
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "project.export") return SnapshotReply(args, TextListEntry(Convert.ToString(((IList<object>)args["guids"])[0]), state));
                if (method == "objects.fields") return TextListReply(state);
                if (method == "objects.listremove")
                {
                    removed = Convert.ToInt32(args["index"]);
                    ((IList<object>)state["TextList"]).RemoveAt(removed);
                    return new Dictionary<string, object>();
                }
                if (method == "objects.setfield") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(1, removed);
        }

        [Fact]
        public void Reordered_text_list_rows_change_nothing_in_the_IDE()
        {
            var file = TextListFile();
            File.WriteAllText(file, "TextID,TextDefault\n705,This is stabur Runtime under \n212,Start\n978,This is stabur Runtime under arm VM\n");
            var writes = new List<string>();
            try
            {
                ImportCommand.Execute(ImportCall(null, (method, args) =>
                {
                    writes.Add(method);
                    if (method == "project.tree") return TextListTree();
                    if (method == "objects.fields") return TextListReply(TextListFields());
                    throw new InvalidOperationException("unexpected call " + method);
                }));
            }
            catch (CliFailure failure) { Assert.DoesNotContain("order", failure.Message); }
            Assert.DoesNotContain(writes, method => method.StartsWith("objects.list", StringComparison.Ordinal) || method == "objects.setfield");
        }

        [Fact]
        public void Reports_a_native_conflict_with_exit_code_two_without_force()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, Regex.Replace(File.ReadAllText(file), "<Single Name=\"Priority\" Type=\"string\">[^<]*</Single>",
                "<Single Name=\"Priority\" Type=\"string\">5</Single>"));
            var ideSnapshot = Path.Combine(_root, "ide-conflict.xml");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var taskMeta = document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Task"));
            taskMeta.Parent.Descendants().First(element => (string)element.Attribute("Name") == "Priority").Value = "2";
            document.Save(ideSnapshot);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.export") { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(key.Split('/'));
                throw new InvalidOperationException("unexpected mutation " + method);
            }, ideStamp: "session:changed"));
            var answer = ImportCommand.Build(result);
            Assert.Equal(2, answer.ExitCode);
            Assert.Contains("conflict Task " + ExportCommand.Relative(view, file), answer.Details);
            Assert.DoesNotContain("objects.replace", calls);
            // Both files' texts, for a window to show them side by side; the file names it for --take.
            var conflict = (IDictionary<string, object>)((IList<object>)Json.Parse(Json.Serialize(result["conflicts"])))[0];
            Assert.Equal(ExportCommand.Relative(view, file), conflict["key"]);
            Assert.Contains("<Single Name=\"Priority\" Type=\"string\">5</Single>", Convert.ToString(conflict["disk"]));
            Assert.Contains("<Single Name=\"Priority\" Type=\"string\">2</Single>", Convert.ToString(conflict["ide"]));
        }

        [Theory]
        [InlineData("disk")]
        [InlineData("ide")]
        public void Import_take_settles_a_native_conflict_named_by_its_file(string side)
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, Regex.Replace(File.ReadAllText(file), "<Single Name=\"Priority\" Type=\"string\">[^<]*</Single>",
                "<Single Name=\"Priority\" Type=\"string\">5</Single>"));
            var ideSnapshot = Path.Combine(_root, "ide-conflict.xml");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var taskMeta = document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Task"));
            taskMeta.Parent.Descendants().First(element => (string)element.Attribute("Name") == "Priority").Value = "2";
            document.Save(ideSnapshot);
            var path = ExportCommand.Relative(view, file);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var calls = new List<string>();
            var exported = new List<string>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--take", path + "=" + side }, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.export" && args.TryGetValue("guids", out var guids)) exported.AddRange(((IList<object>)guids).Select(Convert.ToString));
                if (method == "project.export") { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(key.Split('/'));
                return new Dictionary<string, object>();
            }, ideStamp: "session:changed"));
            Assert.False(result.ContainsKey("conflicts"));
            Assert.Equal(side == "disk", calls.Contains("objects.replace"));
            // The IDE's side is the object's own export, written to its file; the disk's
            // goes in after the IDE's went on refs/cts/overwritten.
            Assert.Equal(side == "ide", exported.Contains("11111111-1111-1111-1111-111111111111"));
            Assert.Equal(side == "disk", result.ContainsKey("overwritten_ide_changes"));
        }

        // A text list both sides changed: the disk's row 212 is *disk*, the IDE's
        // row *ideRow* is *ideText*; the calls the import made, its answer and the file.
        (List<string> calls, IDictionary<string, object> result, string file) TextListBothChanged(string disk, int ideRow, string ideText, params string[] flags) =>
            TextListBothChanged("TextID,TextDefault\n212," + disk + "\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n",
                rows => ((IDictionary<string, object>)rows[ideRow])["TextDefault"] = ideText, flags);

        // A text list both sides changed: the disk's .csv is *csv*, *ide* changes the IDE's rows.
        (List<string> calls, IDictionary<string, object> result, string file) TextListBothChanged(string csv, Action<IList<object>> ide, params string[] flags)
        {
            var file = TextListFile();
            File.WriteAllText(file, csv);
            var state = TextListFields();
            ide((IList<object>)state["TextList"]);
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(flags, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return TextListTree();
                if (method == "project.export") return SnapshotReply(args, TextListEntry(args.TryGetValue("guids", out var guids) ? Convert.ToString(((IList<object>)guids)[0]) : "{11111111-1111-1111-1111-111111111111}", state));
                if (method == "objects.fields") return TextListReply(state);
                if (method == "objects.setfield")
                {
                    var match = Regex.Match(Convert.ToString(args["path"]), @"TextList\[(\d+)\]\.TextDefault");
                    if (match.Success) ((IDictionary<string, object>)((IList<object>)state["TextList"])[int.Parse(match.Groups[1].Value)])["TextDefault"] = args["value"];
                    return new Dictionary<string, object>();
                }
                if (method == "objects.listadd")
                {
                    ((IList<object>)state["TextList"]).Insert(Convert.ToInt32(args["at"]), new Dictionary<string, object>((IDictionary<string, object>)args["fields"]));
                    return new Dictionary<string, object>();
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            return (calls, result, file);
        }

        // Rows each side added at the end of the list, as cts visu from-svg adds its
        // texts on disk and the IDE gives a text an id of its own, are no conflict.
        [Fact]
        public void A_text_list_both_sides_added_rows_to_merges_them()
        {
            var (calls, result, file) = TextListBothChanged("TextID,TextDefault\n212,Start\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n979,Pump on\n",
                rows => rows.Insert(rows.Count - 1, new Dictionary<string, object> { { "TextID", "1000" }, { "TextDefault", "Valve open" } }));
            Assert.False(result.ContainsKey("conflicts"), Json.Serialize(result));
            Assert.Equal(new[] { "GlobalTextList" }, (IList<string>)result["merged"]);
            Assert.Contains("objects.listadd", calls);
            Assert.Contains("978,This is stabur Runtime under arm VM\n979,Pump on\n1000,Valve open\n", File.ReadAllText(file).Replace("\r\n", "\n"));
        }

        // A row both sides gave other texts is a conflict, and the name its line shows settles it.
        [Fact]
        public void Import_take_settles_a_text_list_conflict_by_the_name_its_line_shows()
        {
            var (_, conflicted, _) = TextListBothChanged("Begin", 0, "Go");
            Assert.Contains(ImportCommand.Build(conflicted).Details, line => line.StartsWith("conflict GlobalTextList POUs/GlobalTextList.csv"));
            var (calls, result, file) = TextListBothChanged("Begin", 0, "Go", "--take", "GlobalTextList=disk");
            Assert.False(result.ContainsKey("conflicts"), Json.Serialize(result));
            Assert.False(result.ContainsKey("refused"), Json.Serialize(result));
            Assert.Contains("objects.setfield", calls);
            Assert.Contains("212,Begin\n", File.ReadAllText(file).Replace("\r\n", "\n"));
        }

        [Fact]
        public void A_text_list_both_sides_changed_in_other_rows_gets_both()
        {
            var (calls, result, file) = TextListBothChanged("Begin", 2, "This is stabur Runtime under QEMU");
            Assert.False(result.ContainsKey("conflicts"), Json.Serialize(result));
            Assert.Contains("objects.setfield", calls);
            Assert.Equal(new[] { "GlobalTextList" }, (IList<string>)result["merged"]);
            Assert.Contains("212,Begin", File.ReadAllText(file));
            Assert.Contains("978,This is stabur Runtime under QEMU", File.ReadAllText(file));
        }

        [Fact]
        public void A_text_list_both_sides_changed_in_the_same_row_is_a_conflict_with_both_texts()
        {
            var (calls, result, file) = TextListBothChanged("Begin", 0, "Go");
            Assert.DoesNotContain("objects.setfield", calls);
            Assert.Equal(2, ImportCommand.Build(result).ExitCode);
            var conflict = (IDictionary<string, object>)((IList<object>)Json.Parse(Json.Serialize(result["conflicts"])))[0];
            Assert.Equal("POUs/GlobalTextList.csv", conflict["key"]);
            Assert.Contains("212,Begin", Convert.ToString(conflict["disk"]));
            Assert.Contains("212,Go", Convert.ToString(conflict["ide"]));
            Assert.Contains("212,Begin", File.ReadAllText(file));
        }

        [Theory]
        [InlineData("disk", "Begin")]
        [InlineData("ide", "Go")]
        public void Import_take_settles_a_text_list_conflict(string side, string row)
        {
            var (calls, result, file) = TextListBothChanged("Begin", 0, "Go", "--take", "POUs/GlobalTextList.csv=" + side);
            Assert.False(result.ContainsKey("conflicts"), Json.Serialize(result));
            Assert.Equal(side == "disk", calls.Contains("objects.setfield"));
            Assert.Contains("212," + row + "\n", File.ReadAllText(file).Replace("\r\n", "\n"));
        }

        [Theory]
        [InlineData("disk")]
        [InlineData("ide")]
        public void Sync_take_settles_a_native_conflict_on_the_chosen_side(string side)
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(file, Regex.Replace(File.ReadAllText(file), "<Single Name=\"Priority\" Type=\"string\">[^<]*</Single>",
                "<Single Name=\"Priority\" Type=\"string\">5</Single>"));
            var ideSnapshot = Path.Combine(_root, "ide-conflict.xml");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var taskMeta = document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Task"));
            taskMeta.Parent.Descendants().First(element => (string)element.Attribute("Name") == "Priority").Value = "2";
            document.Save(ideSnapshot);
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var calls = new List<string>();
            var exported = new List<string>();
            var result = ImportCommand.Execute(SyncCall(new[] { "--take", side }, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.export" && args.TryGetValue("guids", out var guids)) exported.AddRange(((IList<object>)guids).Select(Convert.ToString));
                if (method == "project.export") { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(key.Split('/'));
                return new Dictionary<string, object>();
            }, ideStamp: "session:changed"));
            Assert.False(result.ContainsKey("conflicts"));
            Assert.Equal(side == "disk", calls.Contains("objects.replace"));
            // The IDE side is the object's own export, written to its file.
            Assert.Equal(side == "ide", exported.Contains("11111111-1111-1111-1111-111111111111"));
        }

        [Fact]
        public void Gives_the_ide_a_text_list_xml_with_the_rows_of_its_csv()
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "POUs", "GlobalTextList.xml");
            File.WriteAllText(file, File.ReadAllText(file).Replace("<List Name=\"Languages\" Type=\"System.Collections.ArrayList\" />",
                "<List Name=\"Languages\" Type=\"System.Collections.ArrayList\"><Single Type=\"string\">en</Single></List>"));
            var baseline = Path.Combine(Fixture, "expected", "POUs", "GlobalTextList.xml");
            var sent = Path.Combine(_root, "sent.xml");
            IDictionary<string, object> replaced = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "objects.export") return NativeReply(replaced == null ? baseline : sent, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "objects.replace")
                {
                    replaced = new Dictionary<string, object>(args);
                    File.WriteAllText(sent, Convert.ToString(args["xml"]));
                    return new Dictionary<string, object>();
                }
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(sent));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var rows = XDocument.Parse(Convert.ToString(replaced["xml"])).Descendants().Where(element => (string)element.Attribute("Type") == "{53da1be7-ad25-47c3-b0e8-e26286dad2e0}").ToList();
            Assert.Equal(new[] { "212", "705", "978" }, rows.Select(row => row.Elements().First(element => (string)element.Attribute("Name") == "TextID").Value));
            Assert.All(rows, row => Assert.Single(row.Elements().Single(element => (string)element.Attribute("Name") == "LanguageTexts").Elements()));
            Assert.False(result.ContainsKey("partial"), Json.Serialize(result));
            // The file keeps its rows in the .csv, the .xml only the rest.
            Assert.DoesNotContain("TextDefault", File.ReadAllText(file));
            Assert.Contains("<Single Type=\"string\">en</Single>", File.ReadAllText(file));
        }

        [Fact]
        public void A_language_added_to_a_text_lists_xml_and_csv_at_once_goes_with_the_xml()
        {
            var csv = TextListFile();
            File.WriteAllText(csv, "TextID,TextDefault,en\n212,Start,Begin\n705,This is stabur Runtime under ,Runtime\n978,This is stabur Runtime under arm VM,Arm\n");
            var file = Path.ChangeExtension(csv, ".xml");
            File.WriteAllText(file, File.ReadAllText(file).Replace("<List Name=\"Languages\" Type=\"System.Collections.ArrayList\" />",
                "<List Name=\"Languages\" Type=\"System.Collections.ArrayList\"><Single Type=\"string\">en</Single></List>"));
            var baseline = Path.Combine(Fixture, "expected", "POUs", "GlobalTextList.xml");
            var sent = Path.Combine(_root, "sent.xml");
            IDictionary<string, object> replaced = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TextListTree();
                if (method == "objects.export") return NativeReply(replaced == null ? baseline : sent, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "objects.replace")
                {
                    replaced = new Dictionary<string, object>(args);
                    File.WriteAllText(sent, Convert.ToString(args["xml"]));
                    return new Dictionary<string, object>();
                }
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(sent));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            var texts = XDocument.Parse(Convert.ToString(replaced["xml"])).Descendants()
                .Where(element => (string)element.Attribute("Name") == "LanguageTexts").Select(element => element.Elements().Single().Value);
            Assert.Equal(new[] { "Begin", "Runtime", "Arm" }, texts);
        }

        string TextListFile()
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "POUs", "GlobalTextList.csv");
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.Copy(Path.Combine(Fixture, "expected", "POUs", "GlobalTextList.csv"), file, true);
            return file;
        }

        static string TextListEntry(string guid, IDictionary<string, object> state)
        {
            var document = XDocument.Load(Path.Combine(Fixture, "expected", "POUs", "GlobalTextList.xml"), LoadOptions.PreserveWhitespace);
            document.Descendants().First(element => (string)element.Attribute("Name") == "Guid").Value = guid;
            var list = document.Descendants().First(element => (string)element.Attribute("Name") == "TextList");
            list.RemoveNodes();
            foreach (var row in (IList<object>)state["TextList"])
            {
                var fields = (IDictionary<string, object>)row;
                list.Add(new XElement("Single", new XAttribute("Type", "{53da1be7-ad25-47c3-b0e8-e26286dad2e0}"), new XAttribute("Method", "IArchivable"),
                    new XElement("Single", new XAttribute("Name", "TextID"), new XAttribute("Type", "string"), Convert.ToString(fields["TextID"])),
                    new XElement("Single", new XAttribute("Name", "TextDefault"), new XAttribute("Type", "string"), Convert.ToString(fields["TextDefault"])),
                    new XElement("List", new XAttribute("Name", "LanguageTexts"), new XAttribute("Type", "System.Collections.ArrayList"))));
            }
            return document.Root.ToString(SaveOptions.DisableFormatting);
        }

        // `project.export {path, guids}`: a snapshot holding these entries, the
        // IDE's objects as the export reads them.
        static IDictionary<string, object> SnapshotReply(IDictionary<string, object> args, params string[] entries)
        {
            var body = string.Concat(entries.Select(entry => XDocument.Parse(entry.TrimStart('\uFEFF'), LoadOptions.PreserveWhitespace).Root.ToString(SaveOptions.DisableFormatting)));
            File.WriteAllText(Convert.ToString(args["path"]), "<ExportFile><StructuredView Guid=\"{00000000-0000-0000-0000-000000000001}\"><Single xml:space=\"preserve\"><List2 Name=\"EntryList\">"
                + body + "</List2></Single></StructuredView></ExportFile>");
            return new Dictionary<string, object>();
        }

        static IDictionary<string, object> TextListTree()
        {
            var tree = Tree(new[] { "GlobalTextList" });
            var node = ((IList<IDictionary<string, object>>)tree["children"])[0];
            node["type"] = "63784cbb-9ba0-45e6-9d69-babf3f040511";
            return tree;
        }

        static IDictionary<string, object> TextListFields()
        {
            return new Dictionary<string, object>
            {
                { "Languages", new List<object>() },
                { "TextList", new List<object>
                    {
                        new Dictionary<string, object> { { "TextID", "212" }, { "TextDefault", "Start" } },
                        new Dictionary<string, object> { { "TextID", "705" }, { "TextDefault", "This is stabur Runtime under " } },
                        new Dictionary<string, object> { { "TextID", "978" }, { "TextDefault", "This is stabur Runtime under arm VM" } },
                        new Dictionary<string, object> { { "TextID", "" }, { "TextDefault", "" } },
                    } },
            };
        }

        static IDictionary<string, object> TextListReply(IDictionary<string, object> fields)
        {
            return new Dictionary<string, object> { { "name", "GlobalTextList" }, { "fields", fields } };
        }

        static string NativeValue(string content, string name)
        {
            return XDocument.Parse(content).Descendants().First(element => (string)element.Attribute("Name") == name).Value;
        }

        static IDictionary<string, object> NativeReply(string file, string guid)
        {
            var entry = XDocument.Load(file, LoadOptions.PreserveWhitespace);
            var objects = new List<object>
            {
                new Dictionary<string, object>
                {
                    { "guid", guid }, { "meta", AgentExportMember.Of(entry, "MetaObject") }, { "object", AgentExportMember.Of(entry, "Object") },
                },
            };
            return new Dictionary<string, object> { { "objects", objects } };
        }

        [Fact]
        public void ImportAppliesPragmaBuildFlagsAfterWritingText()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            File.WriteAllText(file, "(* cds-text-sync: ExcludeFromBuild *)\n" + File.ReadAllText(file).Replace("END_PROGRAM", "// flag and text edit\nEND_PROGRAM"));
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            IDictionary<string, object> current = new Dictionary<string, object>();
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.setfield") return new Dictionary<string, object>();
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", new[] { new Dictionary<string, object>(current) } },
                };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(calls.IndexOf("objects.settext") < calls.IndexOf("objects.setfield"));
            Assert.Equal(new[] { "ExcludeFromBuild" }, ((IEnumerable<object>)result["settings"]).Cast<string>());
        }

        [Fact]
        public void ForceMakesAnObjectTheIdeDeletedAgainFromItsFile()
        {
            var view = ViewFolder.Of(_root);
            var diskItem = StViewReader.Read(view).Objects.First(item => item.Path.Last() == "F_Scale");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "F_Scale")).Parent.Remove();
            var ideSnapshot = Path.Combine(_root, "ide-deleted.xml");
            document.Save(ideSnapshot);
            SyncBase.SaveStamp(StampPath(), _project, "session:changed", GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var creates = new List<string>();
            var current = new Dictionary<string, object>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.export") { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(diskItem.Path.Take(diskItem.Path.Length - 1).ToArray());
                if (method == "objects.create") { creates.Add(Convert.ToString(args["name"])); return new Dictionary<string, object> { { "guid", "44444444-4444-4444-4444-444444444444" } }; }
                if (method == "objects.settext") { current.Clear(); foreach (var pair in args) current[pair.Key] = pair.Value; return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { new Dictionary<string, object>(current) } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(creates.SequenceEqual(new[] { "F_Scale" }), Json.Pretty(result));
        }

        [Fact]
        public void ForceKeepsTheIDEFileOnOverwrittenRefBeforeWritingDiskText()
        {
            var view = ViewFolder.Of(_root);
            var diskItem = StViewReader.Read(view).Objects.First(item => item.Path.Last() == "MAIN");
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = Regex.Replace(snapshot, @"PROGRAM MAIN\r?\n\(\* t76 timing probe \*\)", "PROGRAM MAIN\n(* IDE side edit *)");
            Assert.NotEqual(snapshot, changedSnapshot);
            SyncBase.SaveStamp(StampPath(), _project, "session:changed", GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            IDictionary<string, object> written = null;
            var current = new Dictionary<string, object>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(diskItem.Path);
                if (method == "objects.settext")
                {
                    GitRepository.Run(_root, "show-ref --verify --quiet refs/cts/overwritten");
                    written = new Dictionary<string, object>(args);
                    current.Clear(); foreach (var pair in args) current[pair.Key] = pair.Value;
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", new[] { new Dictionary<string, object>(current) } },
                };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(written != null, Json.Pretty(result));
            var viewRelative = ExportCommand.Relative(_root, view);
            var kept = GitRun.In(_root, "show " + ProcessArgs.Quote("refs/cts/overwritten:" + viewRelative + "/" + diskItem.File));
            Assert.True(kept.ExitCode == 0, kept.Error + "\n" + GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/overwritten"));
            Assert.Contains("IDE side edit", kept.Output);
            Assert.DoesNotContain("IDE side edit", Convert.ToString(written["declaration"]));
            Assert.Equal(new[] { diskItem.Key }, ((IEnumerable<object>)result["overwritten_ide_changes"]).Cast<string>());
        }

        [Fact]
        public void MergesNonOverlappingTextEditsIntoTheIDEAndTheObjectFile()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            var original = File.ReadAllText(file);
            File.WriteAllText(file, original.Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM"));
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := GVL_Bench.eMode; // IDE edit");
            Assert.Contains("eObservedMode := GVL_Bench.eMode;", original);
            IDictionary<string, object> current = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { current } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.NotNull(current);
            Assert.False(result.ContainsKey("partial"), Json.Pretty(result));
            Assert.Contains("IDE edit", Convert.ToString(current["implementation"]));
            Assert.Contains("disk edit", Convert.ToString(current["implementation"]));
            Assert.Equal(new[] { "MAIN" }, ((IEnumerable<object>)result["merged"]).Cast<string>());
            var both = original.Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM").Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := GVL_Bench.eMode; // IDE edit");
            Assert.Equal(both, File.ReadAllText(file));
        }

        [Fact]
        public void LeavesAnOverlappingTextConflictUnwrittenAndPartial()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var diskText = File.ReadAllText(file);
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            var writes = 0;
            IDictionary<string, object> current = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { writes++; current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { current } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(0, writes);
            Assert.Equal(diskText, File.ReadAllText(file));
            Assert.True(Equals(result["partial"], true));
            Assert.Contains("MAIN", Convert.ToString(result["partial_reason"]));
            Assert.Single((System.Collections.IEnumerable)result["conflicts"]);
        }

        [Fact]
        public void A_saving_import_with_a_conflict_writes_the_rest_and_does_not_save()
        {
            var view = ViewFolder.Of(_root);
            var objects = StViewReader.Read(view).Objects;
            var main = objects.First(candidate => candidate.Path.Last() == "MAIN");
            var mainFile = Path.Combine(view, main.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(mainFile, File.ReadAllText(mainFile).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var scale = objects.First(candidate => candidate.Path.Last() == "F_Scale");
            var scaleFile = Path.Combine(view, scale.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(scaleFile, File.ReadAllText(scaleFile).Replace("F_Scale := x * k;", "F_Scale := k * x;"));
            var changedSnapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml")).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            var written = new List<IDictionary<string, object>>();
            var saves = 0;
            var call = ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(main.Path);
                if (method == "objects.settext") { written.Add(new Dictionary<string, object>(args)); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", written.ToArray() } };
                if (method == "project.save") { saves++; return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed");
            call.Options.Params["save"] = true;
            var result = ImportCommand.Execute(call);
            Assert.Single(written);
            Assert.Single((System.Collections.IEnumerable)result["conflicts"]);
            Assert.True(Equals(result["partial"], true));
            Assert.Equal(0, saves);
            Assert.Equal(false, result["saved"]);
        }

        [Fact]
        public void ADryRunNamesTheConflictTheImportWouldLeave()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var changedSnapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml")).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            var answer = ImportCommand.Build(result);
            Assert.Contains(answer.Pairs, pair => pair.Key == "conflicts" && Equals(pair.Value, 1));
            Assert.Contains(answer.Details, line => line.StartsWith("conflict MAIN ") && line.EndsWith("the same lines"));
            Assert.Contains(answer.Details, line => line.StartsWith("Keep the disk text: cts import --take disk. Keep the IDE text: cts import --take ide. One object: --take KEY=disk"));
            // The conflict carries both sides' text and the key --take names it by.
            var conflict = ((System.Collections.IEnumerable)result["conflicts"]).Cast<IDictionary<string, object>>().Single();
            Assert.Equal(item.Key, conflict["key"]);
            Assert.Contains("eObservedMode := Disk;", Convert.ToString(conflict["disk"]));
            Assert.Contains("eObservedMode := IDE;", Convert.ToString(conflict["ide"]));
            Assert.Contains(StPragma.ImplementationMarker, Convert.ToString(conflict["ide"]));
        }

        [Theory]
        [InlineData("disk")]
        [InlineData("ide")]
        public void Import_take_settles_one_overlapping_object_by_its_key_and_its_text_goes_to_both(string side)
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var changedSnapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml")).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            var written = new List<string>();
            IDictionary<string, object> current = null;
            var result = ImportCommand.Execute(ImportCall(new[] { "--take", item.Key + "=" + side }, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { written.Add(Convert.ToString(args["implementation"])); current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { current } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.False(result.ContainsKey("conflicts"));
            if (side == "disk") Assert.Contains(written, text => text.Contains("eObservedMode := Disk;"));
            else
            {
                Assert.Empty(written);
                Assert.Contains("eObservedMode := IDE;", File.ReadAllText(file));
            }
        }

        [Fact]
        public void Import_take_refuses_a_key_no_conflicting_object_has()
        {
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(new[] { "--take", "Nowhere/Nothing=disk" }, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed")));
            Assert.Contains("--take Nowhere/Nothing=disk: no object there changed both in the IDE and on disk", failure.Message);
        }

        [Fact]
        public void SyncWritesAnIdeBodyIntoAFileWrittenWithoutOne()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            var exported = File.ReadAllText(file);
            var marker = exported.IndexOf("// --- implementation ---", StringComparison.Ordinal);
            File.WriteAllText(file, exported.Substring(0, marker) + exported.Substring(exported.IndexOf("END_PROGRAM", marker, StringComparison.Ordinal)));
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            SyncBase.SaveStamp(StampPath(), _project, _stamp, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), snapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(exported, File.ReadAllText(file));
            Assert.Contains(item.File, ((IEnumerable<object>)result["to_disk"]).Cast<string>());
        }

        [Fact]
        public void SyncWritesAnIdeOnlyTextEditToTheFileAndCarriesItsBase()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            var originalBase = GitRepository.Run(_root, "rev-parse refs/cts/base").Trim();
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := GVL_Bench.eMode; // IDE edit");
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Contains("IDE edit", File.ReadAllText(file));
            Assert.Contains(item.File, ((IEnumerable<object>)result["to_disk"]).Cast<string>());
            Assert.NotEqual(originalBase, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
        }

        [Fact]
        public void CommitTakesTheDiskAsItIsAndWarnsOfTheIdeEdit()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := GVL_Bench.eMode; // IDE edit");
            var call = Call("commit", new[] { "-m", "first state", "--tag", "v1" }, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, null, "session:changed");
            var marks = _sources.Count;
            var result = call.Command.Execute(call);
            Assert.Equal(true, result["committed"]);
            Assert.Equal("main", result["branch"]);
            Assert.Equal("first state", GitRepository.Run(_root, "log -1 --format=%s").Trim());
            Assert.DoesNotContain("IDE edit", GitRepository.Run(_root, "show HEAD:" + ProcessArgs.Quote(Path.GetRelativePath(_root, view).Replace('\\', '/') + "/" + item.File)));
            Assert.Equal(GitRepository.Run(_root, "rev-parse HEAD").Trim(), GitRepository.Run(_root, "rev-parse v1^{commit}").Trim());
            Assert.Equal("", GitRepository.Run(_root, "status --porcelain"));
            Assert.Equal(marks, _sources.Count);
            var line = Verdict.Line(call.Command.Build(result).Status, "commit", call.Command.Build(result).Pairs);
            Assert.StartsWith("ok commit branch=main commit=", line);
            Assert.Contains(" ide_differs=1", line);
        }

        [Fact]
        public void CommitLeavesAProjectFileOutAndTagsHeadWhenNothingChanged()
        {
            Git("add -A");
            Git("commit -q -m start");
            File.WriteAllText(Path.Combine(_root, "copy.project"), "binary");
            var call = Call("commit", new[] { "-m", "again", "--tag", "v2" }, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "Application" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, null, null);
            var result = call.Command.Execute(call);
            Assert.Equal(false, result["committed"]);
            Assert.Equal("start", GitRepository.Run(_root, "log -1 --format=%s").Trim());
            Assert.Equal(GitRepository.Run(_root, "rev-parse HEAD").Trim(), GitRepository.Run(_root, "rev-parse v2^{commit}").Trim());
            Assert.Equal("?? copy.project", GitRepository.Run(_root, "status --porcelain").Trim());
        }

        [Fact]
        public void CommitOffABranchIsRefused()
        {
            Git("add -A");
            Git("commit -q -m start");
            Git("switch -q --detach");
            var call = Call("commit", new[] { "-m", "x" }, (method, args) => throw new InvalidOperationException("unexpected agent call " + method), false, null, null);
            var failure = Assert.Throws<CliFailure>(() => call.Command.Execute(call));
            Assert.StartsWith("not on a branch", failure.Message, StringComparison.Ordinal);
        }

        [Fact]
        public void CheckoutCarriesChangedFileIntoTheIdeAndSaves()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            Git("add -A");
            Git("commit -q -m baseline");
            Git("switch -q -c feature");
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// branch edit\nEND_PROGRAM"));
            Git("add -A");
            Git("commit -q -m feature");
            Git("switch -q main");
            var current = new Dictionary<string, object> { { "declaration", Strip(item.Declaration) }, { "implementation", item.Implementation } };
            var writes = 0;
            var saves = 0;
            var call = Call("checkout", new[] { "feature" }, (method, args) =>
            {
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext")
                {
                    writes++;
                    foreach (var part in new[] { "declaration", "implementation" })
                    {
                        if (args.ContainsKey(part)) current[part] = args[part];
                    }
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts")
                {
                    var answer = new Dictionary<string, object> { { "guid", "11111111-1111-1111-1111-111111111111" } };
                    foreach (var pair in current) answer[pair.Key] = pair.Value;
                    return new Dictionary<string, object> { { "objects", new[] { answer } } };
                }
                if (method == "project.save")
                {
                    saves++;
                    return new Dictionary<string, object>();
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, null, _stamp);
            var imported = call.Command.Execute(call);
            Assert.Equal("feature", GitRepository.Position(_root)["branch"]);
            Assert.True(writes > 0);
            Assert.Equal(1, saves);
            Assert.Equal(true, imported["saved"]);
        }

        [Fact]
        public void CheckoutImportRefusalRestoresStartingBranch()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            Git("add -A");
            Git("commit -q -m baseline");
            Git("switch -q -c feature");
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// denied branch edit\nEND_PROGRAM"));
            Git("add -A");
            Git("commit -q -m feature");
            Git("switch -q main");
            var call = Call("checkout", new[] { "feature" }, (method, args) =>
            {
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, new[] { "sync_import_text" }, _stamp);
            var failure = Assert.Throws<CliFailure>(() => call.Command.Execute(call));
            Assert.Contains("cannot carry feature into the IDE", failure.Message);
            Assert.Contains("back on main", failure.Message);
            Assert.Equal("main", GitRepository.Position(_root)["branch"]);
        }

        [Fact]
        public void CheckoutRefusesWhenTheIdeAndFolderDiffer()
        {
            Git("add -A");
            Git("commit -q -m baseline");
            Git("switch -q -c feature");
            Git("switch -q main");
            var call = Call("checkout", new[] { "feature" }, (method, args) =>
            {
                if (method == "project.export")
                {
                    var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
                    File.WriteAllText(Convert.ToString(args["path"]), snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := GVL_Bench.eMode; // IDE edit"));
                    return new Dictionary<string, object>();
                }
                if (method == "project.tree") return Tree(new[] { "Application" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, null, "session:ide-edit");
            var failure = Assert.Throws<CliFailure>(() => call.Command.Execute(call));
            Assert.Contains("differ", failure.Message);
            Assert.Equal("main", GitRepository.Position(_root)["branch"]);
        }

        [Fact]
        public void SyncWritesAnIdeOnlyNativeChangeAsTheExportWriterDoes()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var snapshotPath = Path.Combine(_root, "ide-native.xml");
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var meta = snapshot.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Task"));
            meta.Parent.Descendants().First(element => (string)element.Attribute("Name") == "Priority").Value = "2";
            snapshot.Save(snapshotPath);
            var expected = ViewExport.NativeBytes(meta.Parent, false);
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(snapshotPath, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(key.Split('/'));
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(expected, File.ReadAllBytes(file));
            Assert.Contains(ExportCommand.Relative(view, file), ((IEnumerable<object>)result["to_disk"]).Cast<string>());
        }

        // A whole folder the IDE added (a new device's) is created on disk.
        [Theory]
        [InlineData("sync", true, false)]
        [InlineData("sync", true, true)]
        [InlineData("import", false, false)]
        public void ANativeObjectTheIdeAddedIsWrittenBySyncAndLeftByImport(string command, bool written, bool newFolder)
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Task.xml", SearchOption.AllDirectories).Single();
            var key = ExportCommand.Relative(view, Path.GetDirectoryName(file)) + "/Task";
            var viewRelative = ExportCommand.Relative(_root, view);
            var basePath = (viewRelative == "." ? "" : viewRelative.TrimEnd('/') + "/") + ExportCommand.Relative(view, file);
            var expected = File.ReadAllBytes(file);
            if (newFolder) Directory.Delete(Path.GetDirectoryName(file), true);
            else File.Delete(file);
            var gone = newFolder ? basePath.Substring(0, basePath.LastIndexOf('/') + 1) : basePath;
            var tracked = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base").Split('\n')
                .Select(path => path.Trim()).Where(path => path.Length > 0 && !(newFolder ? path.StartsWith(gone, StringComparison.Ordinal) : path == basePath)).ToList();
            SyncBase.Record(_root, viewRelative, tracked);
            var result = ImportCommand.Execute(Call(command, null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(key.Split('/'));
                throw new InvalidOperationException("unexpected agent call " + method);
            }, false, null, "session:changed"));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Equal(written, File.Exists(file));
            if (written) Assert.Equal(expected, File.ReadAllBytes(file));
            if (newFolder) Assert.True(File.Exists(Path.Combine(Path.GetDirectoryName(file), ".cds-object.xml")), "the container's own file");
        }

        [Theory]
        [InlineData("GVL_Fixture", "PLC_Stabur/Plc Logic/Application/GVL_Fixture.st")]
        [InlineData("Visualization", "PLC_Stabur/Plc Logic/Application/Visualization.xml")]
        [InlineData("GlobalTextList", "POUs/GlobalTextList.xml", "POUs/GlobalTextList.csv")]
        public void SyncRemovesTheFilesOfAnObjectTheIdeDeleted(string name, params string[] files)
        {
            var view = ViewFolder.Of(_root);
            Assert.All(files, file => Assert.True(File.Exists(Path.Combine(view, file)), file));
            var result = ImportCommand.Execute(SyncCall(null, IdeWithout(name), ideStamp: "session:changed"));
            Assert.All(files, file => Assert.False(File.Exists(Path.Combine(view, file)), file));
            Assert.Contains(name, ((IEnumerable<object>)result["ide_removed"]).Cast<string>());
            var baseFiles = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base");
            Assert.All(files, file => Assert.DoesNotContain(file, baseFiles));
        }

        // A member's folder below its POU is its pragma's Folder: an import
        // finds a member in a folder by its POU, writes its text and puts it
        // into the folder the pragma names, made first when the POU lacks it.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportPutsAMemberIntoTheFolderItsPragmaNames(bool ideHasTheFolder)
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "FB_Valve.st");
            File.WriteAllText(file, File.ReadAllText(file).Replace("METHOD M_Toggle : BOOL", "(* cds-text-sync: Folder=\"Service members\" *)\nMETHOD M_Toggle : BOOL")
                .Replace("M_Toggle := xOpen;", "M_Toggle := xOpen; // disk edit"));
            var toggle = StViewReader.Read(view).Objects.Single(item => item.Path.Last() == "M_Toggle");
            Assert.Equal("Service members", toggle.Folder);
            var tree = ideHasTheFolder ? TreeWithToggleInFolder(view) : ViewTree(view);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var folderEntry = File.ReadAllText(appContainer)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", "f0000000-0000-0000-0000-000000000002")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">Service members</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType);
            var calls = new List<string>();
            var current = new Dictionary<string, object> { { "declaration", toggle.Declaration }, { "implementation", toggle.Implementation } };
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method + " " + string.Join(" ", args.Where(pair => pair.Key != "declaration" && pair.Key != "implementation").OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value)));
                if (method == "project.tree") return tree;
                if (method == "project.export") return SnapshotReply(args, folderEntry);
                if (method == "objects.settext") return new Dictionary<string, object>();
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { new Dictionary<string, object>(current) { { "guid", Convert.ToString(((IEnumerable<object>)args["guids"]).Single()) } } } } };
                if (method == "objects.create") return new Dictionary<string, object> { { "guid", "f0000000-0000-0000-0000-000000000002" } };
                if (method == "objects.move") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            var guid = calls.Single(call => call.StartsWith("objects.settext ", StringComparison.Ordinal)).Split(' ').Single(part => part.StartsWith("guid=", StringComparison.Ordinal));
            var folder = ideHasTheFolder ? "f0000000-0000-0000-0000-000000000001" : "f0000000-0000-0000-0000-000000000002";
            Assert.Equal(ideHasTheFolder ? 0 : 1, calls.Count(call => call.StartsWith("objects.create kind=folder name=Service members parent_guid=", StringComparison.Ordinal)));
            Assert.Single(calls, call => call.StartsWith("objects.move " + guid + " parent_guid=" + folder + " ", StringComparison.Ordinal));
            // The folder it made lies beside the POU's file as export writes it, so compare finds no difference.
            var folderFile = Path.Combine(Path.GetDirectoryName(file), "FB_Valve.Service members.xml");
            Assert.Equal(!ideHasTheFolder, File.Exists(folderFile));
            if (!ideHasTheFolder) Assert.Contains("FB_Valve.Service members.xml", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base"));
        }

        // A member still in a file of its own, the old layout (FB_Valve.M_Toggle.st),
        // has its folder's file beside its POU's file, as export writes it, not
        // beside the member's.
        [Fact]
        public void ImportPutsTheFolderOfAMemberInAFileOfItsOwnBesideItsPou()
        {
            var view = ViewFolder.Of(_root);
            var directory = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application");
            var valve = Path.Combine(directory, "FB_Valve.st");
            var method = "METHOD M_Toggle : BOOL\n// --- implementation ---\nxOpen := NOT xOpen;\nM_Toggle := xOpen;\nEND_METHOD";
            var text = File.ReadAllText(valve).Replace("\n" + method + "\n", "\n");
            Assert.DoesNotContain("METHOD M_Toggle", text);
            File.WriteAllText(valve, text);
            var member = Path.Combine(directory, "FB_Valve.M_Toggle.st");
            File.WriteAllText(member, "(* cds-text-sync: Folder=\"Service members\" *)\n" + method.Replace("M_Toggle := xOpen;", "M_Toggle := xOpen; // disk edit") + "\n");
            var toggle = StViewReader.Read(view).Objects.Single(item => item.Path.Last() == "M_Toggle");
            Assert.Equal("PLC_Stabur/Plc Logic/Application/FB_Valve.M_Toggle.st", toggle.File);
            Assert.Equal("Service members", toggle.Folder);
            var tree = ViewTree(view);
            var folderGuid = "f0000000-0000-0000-0000-000000000001";
            var calls = new List<string>();
            var result = ImportMemberFolders(tree, toggle, calls, new[] { ("Service members", folderGuid) }, FolderEntry(view, folderGuid, "Service members", GuidOf(tree, "FB_Valve")));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Single(calls, call => IsFolderCreation(call, "Service members"));
            Assert.True(File.Exists(Path.Combine(directory, "FB_Valve.Service members.xml")), string.Join(", ", Directory.GetFiles(directory).Select(Path.GetFileName)));
            Assert.False(File.Exists(Path.Combine(directory, "FB_Valve.M_Toggle.Service members.xml")));
            var baseFiles = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base");
            Assert.Contains("Application/FB_Valve.Service members.xml", baseFiles);
            Assert.DoesNotContain("FB_Valve.M_Toggle.Service members.xml", baseFiles);
        }

        // A member nested two folders deep by its pragma alone: each folder made
        // once, the inner below the outer, each with its file beside the POU's.
        [Fact]
        public void ImportGivesEachNestedFolderOfAMemberItsFileBesideItsPou()
        {
            var view = ViewFolder.Of(_root);
            var directory = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application");
            var valve = Path.Combine(directory, "FB_Valve.st");
            File.WriteAllText(valve, File.ReadAllText(valve)
                .Replace("METHOD M_Toggle : BOOL", "(* cds-text-sync: Folder=\"Service/Old\" *)\nMETHOD M_Toggle : BOOL")
                .Replace("M_Toggle := xOpen;", "M_Toggle := xOpen; // disk edit"));
            var toggle = StViewReader.Read(view).Objects.Single(item => item.Path.Last() == "M_Toggle");
            var tree = ViewTree(view);
            var serviceGuid = "f0000000-0000-0000-0000-000000000001";
            var oldGuid = "f0000000-0000-0000-0000-000000000002";
            var calls = new List<string>();
            var result = ImportMemberFolders(tree, toggle, calls, new[] { ("Service", serviceGuid), ("Old", oldGuid) },
                FolderEntry(view, serviceGuid, "Service", GuidOf(tree, "FB_Valve")), FolderEntry(view, oldGuid, "Old", serviceGuid));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Single(calls, call => IsFolderCreation(call, "Service"));
            Assert.Single(calls, call => IsFolderCreation(call, "Old") && call.Contains(" parent_guid=" + serviceGuid, StringComparison.Ordinal));
            Assert.Single(calls, call => call.StartsWith("objects.move ", StringComparison.Ordinal) && call.Contains(" parent_guid=" + oldGuid, StringComparison.Ordinal));
            Assert.Equal(serviceGuid, NativeValue(File.ReadAllText(Path.Combine(directory, "FB_Valve.Service.xml")), "Guid").Trim('{', '}'));
            Assert.Equal(oldGuid, NativeValue(File.ReadAllText(Path.Combine(directory, "FB_Valve.Service.Old.xml")), "Guid").Trim('{', '}'));
            var baseFiles = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base");
            Assert.Contains("Application/FB_Valve.Service.xml", baseFiles);
            Assert.Contains("Application/FB_Valve.Service.Old.xml", baseFiles);
        }

        // A new POU a branch brings with a member in a folder below it and that
        // folder's file: the folder is made below the POU once the POU is,
        // with its file's guid, not as a folder named FB_New.Service beside it.
        [Fact]
        public void ImportMakesTheFolderOfANewPouBelowItAfterThePou()
        {
            var view = ViewFolder.Of(_root);
            var directory = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application");
            var tree = ViewTree(view);
            var folderGuid = "f0000000-0000-0000-0000-000000000001";
            File.WriteAllText(Path.Combine(directory, "FB_New.st"), "FUNCTION_BLOCK FB_New\nVAR\n\tx : BOOL;\nEND_VAR\nEND_FUNCTION_BLOCK\n\n"
                + "(* cds-text-sync: Folder=\"Service\" *)\nMETHOD M_Run : BOOL\n// --- implementation ---\nM_Run := x;\nEND_METHOD\n");
            File.WriteAllText(Path.Combine(directory, "FB_New.Service.xml"), FolderEntry(view, folderGuid, "Service", "f0000000-0000-0000-0000-0000000000aa"));
            var calls = new List<string>();
            var texts = new Dictionary<string, Dictionary<string, object>>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method + " " + string.Join(" ", args.Where(pair => pair.Key != "declaration" && pair.Key != "implementation" && pair.Key != "xml")
                    .OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value)));
                if (method == "project.tree") return tree;
                if (method == "project.export" && !args.ContainsKey("guids"))
                {
                    File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true);
                    return new Dictionary<string, object>();
                }
                if (method == "project.export") return SnapshotReply(args, FolderEntry(view, folderGuid, "Service", "f0000000-0000-0000-0000-0000000000aa"));
                if (method == "objects.create")
                {
                    var name = Convert.ToString(args["name"]);
                    var guid = args.TryGetValue("guid", out var given) ? Convert.ToString(given) : "f0000000-0000-0000-0000-0000000000" + (name == "FB_New" ? "aa" : "bb");
                    AddFolder(tree, Convert.ToString(args.TryGetValue("parent_guid", out var parent) ? parent : GuidOf(tree, "Application")), name, guid);
                    return new Dictionary<string, object> { { "guid", guid } };
                }
                if (method == "objects.settext") { texts[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", texts.Values.ToArray() } };
                if (method == "objects.move") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.DoesNotContain(calls, call => call.Contains(" name=FB_New.Service ", StringComparison.Ordinal));
            var pou = calls.FindIndex(call => call.StartsWith("objects.create ", StringComparison.Ordinal) && call.Contains(" name=FB_New ", StringComparison.Ordinal));
            var folder = calls.FindIndex(call => IsFolderCreation(call, "Service") && call.Contains(" guid=" + folderGuid, StringComparison.Ordinal)
                && call.Contains(" parent_guid=f0000000-0000-0000-0000-0000000000aa", StringComparison.Ordinal));
            Assert.True(pou >= 0 && folder > pou, string.Join(Environment.NewLine, calls));
            Assert.Single(calls, call => IsFolderCreation(call));
            Assert.Single(calls, call => call.StartsWith("objects.move guid=f0000000-0000-0000-0000-0000000000bb parent_guid=" + folderGuid, StringComparison.Ordinal));
            Assert.Contains("Application/FB_New.Service.xml", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base"));
        }

        // An import of *toggle*'s disk edit against *tree*: the IDE's snapshot is the
        // fixture's, objects.create makes a folder with the guid it is given or the
        // one *made* names for it, and an export by guid answers *entries*.
        IDictionary<string, object> ImportMemberFolders(IDictionary<string, object> tree, StViewObject toggle, List<string> calls,
            (string name, string guid)[] made, params string[] entries)
        {
            var current = new Dictionary<string, object> { { "declaration", toggle.Declaration }, { "implementation", toggle.Implementation } };
            return ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method + " " + string.Join(" ", args.Where(pair => pair.Key != "declaration" && pair.Key != "implementation" && pair.Key != "xml")
                    .OrderBy(pair => pair.Key).Select(pair => pair.Key + "=" + pair.Value)));
                if (method == "project.tree") return tree;
                if (method == "project.export" && !args.ContainsKey("guids"))
                {
                    File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true);
                    return new Dictionary<string, object>();
                }
                if (method == "project.export") return SnapshotReply(args, entries);
                if (method == "objects.settext" || method == "objects.move") return new Dictionary<string, object>();
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { new Dictionary<string, object>(current) { { "guid", Convert.ToString(((IEnumerable<object>)args["guids"]).Single()) } } } } };
                if (method == "objects.create")
                {
                    var name = Convert.ToString(args["name"]);
                    var guid = args.TryGetValue("guid", out var given) ? Convert.ToString(given) : made.Single(level => level.name == name).guid;
                    AddFolder(tree, Convert.ToString(args["parent_guid"]), name, guid);
                    return new Dictionary<string, object> { { "guid", guid } };
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
        }

        // A folder's file: the Application container's own, with the guid, name
        // and type of a folder, below *parent* in the structured view only, as
        // CODESYS keeps a folder: its object has no parent.
        static string FolderEntry(string view, string guid, string name, string parent)
        {
            var container = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            return File.ReadAllText(container)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", guid)
                .Replace("<Single Name=\"ParentGuid\" Type=\"System.Guid\">1e5b3f5c-f0ee-4e98-9930-973ef33b8914</Single>",
                    "<Single Name=\"ParentGuid\" Type=\"System.Guid\">" + Guid.Empty + "</Single>")
                .Replace("<Single Name=\"ParentSVNodeGuid\" Type=\"System.Guid\">1e5b3f5c-f0ee-4e98-9930-973ef33b8914</Single>",
                    "<Single Name=\"ParentSVNodeGuid\" Type=\"System.Guid\">" + parent + "</Single>")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">" + name + "</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType);
        }

        static string GuidOf(IDictionary<string, object> tree, string name) => Equals(tree["name"], name) ? Convert.ToString(tree["guid"])
            : ((IList<IDictionary<string, object>>)tree["children"]).Select(child => GuidOf(child, name)).FirstOrDefault(guid => guid != null);

        // The IDE shows a new folder *name* below the object of *parentGuid*, as once objects.create made it.
        static void AddFolder(IDictionary<string, object> tree, string parentGuid, string name, string guid)
        {
            if (string.Equals(Convert.ToString(tree.TryGetValue("guid", out var own) ? own : null), parentGuid, StringComparison.OrdinalIgnoreCase))
                ((IList<IDictionary<string, object>>)tree["children"]).Add(new Dictionary<string, object>
                    { { "name", name }, { "guid", guid }, { "type", ObjectKinds.FolderType }, { "children", new List<IDictionary<string, object>>() } });
            else foreach (var child in (IList<IDictionary<string, object>>)tree["children"]) AddFolder(child, parentGuid, name, guid);
        }

        static bool IsFolderCreation(string call, string name = null) => call.StartsWith("objects.create ", StringComparison.Ordinal)
            && call.Contains(" kind=folder ", StringComparison.Ordinal) && (name == null || call.Contains(" name=" + name + " ", StringComparison.Ordinal));

        // An import leaves an object the IDE deleted since the last sync as it is
        // and names it: what the IDE did is not lost, and --force is the way back.
        [Fact]
        public void ImportNamesAnObjectTheIdeDeletedAndLeavesItDeleted()
        {
            var file = Path.Combine(ViewFolder.Of(_root), "PLC_Stabur/Plc Logic/Application/GVL_Fixture.st");
            var result = ImportCommand.Execute(ImportCall(null, IdeWithout("GVL_Fixture"), ideStamp: "session:changed"));
            Assert.True(File.Exists(file));
            var kept = ((IEnumerable<IDictionary<string, object>>)result["ide_changed"]).Single();
            Assert.Equal("GVL_Fixture", kept["name"]);
            var answer = ImportCommand.Build(result);
            Assert.Equal(1, answer.Pairs.Single(pair => pair.Key == "ide_changed").Value);
            Assert.Contains("ide_changed GVL_Fixture PLC_Stabur/Plc Logic/Application/GVL_Fixture.st: deleted in the IDE", answer.Details);
            Assert.Equal(Verdict.Partial, answer.Status);
            Assert.Equal(2, answer.ExitCode);
            Assert.StartsWith("the IDE changed 1 object(s) since the last sync (1 deleted) and the import left them", answer.Details[0]);
            Assert.StartsWith("Next: cts import --force creates them again from the files", answer.Details[1]);
        }

        // The IDE reopened a project file saved before the last import: it holds
        // the text an earlier sync recorded. The import leaves it, as any IDE
        // edit, but fails so a build and download after it stop, and says the
        // IDE went back in time, --force the way on.
        [Fact]
        public void An_import_into_a_project_file_saved_before_the_last_import_is_partial_and_says_the_IDE_went_back()
        {
            var view = ViewFolder.Of(_root);
            var main = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, main.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            // The last import carried the edit, and the IDE lost it unsaved.
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(main.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(new object[] { "MAIN" }, (IEnumerable<object>)result["ide_older"]);
            Assert.Empty(_sources);
            var answer = ImportCommand.Build(result);
            Assert.Equal(Verdict.Partial, answer.Status);
            Assert.Equal(2, answer.ExitCode);
            Assert.Contains(answer.Pairs, pair => pair.Key == "ide_older" && Equals(pair.Value, 1));
            Assert.StartsWith("the IDE holds an older version of 1 object(s), as after reopening a project file saved before the last import", answer.Details[0]);
            Assert.StartsWith("Next: cts import --force gives the IDE the folder's text", answer.Details[1]);
        }

        // The IDE reopened a project file saved before the last import, and the
        // folder was edited since: a merge would take the last import's lines,
        // which the IDE lost, out of the folder too. The import leaves the object
        // as it is on both sides and says the IDE went back, --force the way on.
        [Fact]
        public void An_object_edited_on_disk_that_the_IDE_holds_an_older_version_of_is_not_merged()
        {
            var view = ViewFolder.Of(_root);
            var main = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, main.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            var edited = File.ReadAllText(file).Replace("END_PROGRAM", "// disk edit\nEND_PROGRAM");
            File.WriteAllText(file, edited);
            var calls = new List<string>();
            IDictionary<string, object> written = null;
            IDictionary<string, object> Import(params string[] flags) => ImportCommand.Execute(ImportCall(flags, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(main.Path);
                if (method == "objects.settext") { written = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { written } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            var planned = ImportCommand.Build(Import("--dry-run"));
            Assert.DoesNotContain(planned.Details, line => line.StartsWith("merges ", StringComparison.Ordinal));
            Assert.Contains(planned.Details, line => line.StartsWith("ide-older MAIN: changed on disk, and the IDE holds an older version", StringComparison.Ordinal));
            var result = Import();
            Assert.DoesNotContain("objects.settext", calls);
            Assert.Equal(edited, File.ReadAllText(file));
            Assert.Empty((IEnumerable<string>)result["merged"]);
            Assert.Equal(new object[] { "MAIN" }, (IEnumerable<object>)result["ide_older"]);
            Assert.Empty(_sources);
            var answer = ImportCommand.Build(result);
            Assert.Equal(2, answer.ExitCode);
            Assert.StartsWith("the IDE holds an older version of 1 object(s)", answer.Details[0]);
            Assert.StartsWith("Next: cts import --force gives the IDE the folder's text", answer.Details[1]);
            // --take settles it whole: the disk's text, the IDE's kept on refs/cts/overwritten.
            var taken = Import("--take", "MAIN=disk");
            Assert.Contains("eObservedMode := Disk;", Convert.ToString(written["implementation"]));
            Assert.Contains("// disk edit", Convert.ToString(written["implementation"]));
            Assert.Equal(edited, File.ReadAllText(file));
            Assert.False(taken.ContainsKey("ide_older"), Json.Pretty(taken));
            Assert.NotEmpty((IEnumerable<object>)taken["overwritten_ide_changes"]);
        }

        // A text list likewise: the IDE's rows are an earlier sync's, and the rows the last import added stay in the .csv.
        [Fact]
        public void A_text_list_edited_on_disk_that_the_IDE_holds_an_older_version_of_is_not_merged()
        {
            var view = ViewFolder.Of(_root);
            var file = TextListFile();
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            File.WriteAllText(file, "TextID,TextDefault\n212,Start\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n979,Pump on\n");
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            var csv = "TextID,TextDefault\n212,Start\n705,This is stabur Runtime under \n978,This is stabur Runtime under arm VM\n979,Pump on\n980,Valve open\n";
            // The IDE's rows are the first sync's, without the empty row the other tests' IDE ends with.
            var (calls, result, _) = TextListBothChanged(csv, rows => rows.RemoveAt(rows.Count - 1));
            Assert.DoesNotContain("objects.listadd", calls);
            Assert.DoesNotContain("objects.listremove", calls);
            Assert.DoesNotContain("objects.setfield", calls);
            Assert.Equal(csv, File.ReadAllText(file).Replace("\r\n", "\n"));
            Assert.Equal(new object[] { "GlobalTextList" }, (IEnumerable<object>)result["ide_older"]);
            Assert.Equal(2, ImportCommand.Build(result).ExitCode);
        }

        // An edit made in the IDE, no earlier sync's text, fails the import too, and the line names both ways on.
        [Fact]
        public void An_import_that_leaves_an_IDE_edit_is_partial_and_names_compare_and_force()
        {
            var main = StViewReader.Read(ViewFolder.Of(_root)).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var changedSnapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml")).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(main.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.False(result.ContainsKey("ide_older"));
            var answer = ImportCommand.Build(result);
            Assert.Equal(Verdict.Partial, answer.Status);
            Assert.Equal(2, answer.ExitCode);
            Assert.StartsWith("the IDE changed 1 object(s) since the last sync and the import left them as the IDE has them, so the IDE does not hold the folder's code: MAIN", answer.Details[0]);
            Assert.StartsWith("Next: cts compare shows them", answer.Details[1]);
            Assert.Contains("cts import --force", answer.Details[1]);
        }

        // An object only the IDE has leaves the IDE's code the folder's: the import stays ok and names it.
        [Fact]
        public void An_import_that_leaves_an_object_only_the_IDE_has_stays_ok()
        {
            var original = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var sourceMeta = original.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "GVL_Bench"));
            var clone = new XElement(sourceMeta.Parent);
            clone.Descendants().First(element => (string)element.Attribute("Name") == "Guid").Value = "22222222-2222-2222-2222-222222222222";
            clone.Descendants().First(element => (string)element.Attribute("Name") == "Name").Value = "GVL_OnlyIde";
            sourceMeta.Parent.Parent.Add(clone);
            var snapshotPath = Path.Combine(_root, "ide-new-gvl.xml");
            original.Save(snapshotPath);
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(snapshotPath, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "MAIN" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal("GVL_OnlyIde", ((IEnumerable<IDictionary<string, object>>)result["ide_changed"]).Single()["name"]);
            Assert.False(result.ContainsKey("ide_left"));
            var answer = ImportCommand.Build(result);
            Assert.Equal(Verdict.Ok, answer.Status);
            Assert.Null(answer.ExitCode);
        }

        [Fact]
        public void SyncRemovesAFolderTheIdeDeletedWithItsFiles()
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var folder = Path.Combine(Path.GetDirectoryName(appContainer), "Gone");
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, ".cds-object.xml"), File.ReadAllText(appContainer)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", "33333333-3333-3333-3333-333333333333")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">Gone</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType));
            File.WriteAllText(Path.Combine(folder, "GVL_Gone.st"), "VAR_GLOBAL\nEND_VAR\n");
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            SyncBase.SaveStamp(StampPath(), _project, _stamp, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var snapshot = Path.Combine(Fixture, "snapshot.xml");
            ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "MAIN" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.False(Directory.Exists(folder));
            Assert.DoesNotContain("/Gone/", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base"));
        }

        [Fact]
        public void SyncRemovesTheXmlBesideATextObjectOnceTheIdeNeedsItNoMore()
        {
            var view = ViewFolder.Of(_root);
            var withSettings = SnapshotWithAttributeCount("2");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(withSettings, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var beside = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture.xml");
            Assert.True(File.Exists(beside));
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "MAIN" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.False(File.Exists(beside));
            Assert.True(File.Exists(Path.ChangeExtension(beside, ".st")));
            Assert.False(result.ContainsKey("ide_removed"));
        }

        [Fact]
        public void SyncWritesTheXmlBesideATextObjectAsExportDoes()
        {
            var view = ViewFolder.Of(_root);
            var before = SnapshotWithAttributeCount("2");
            var after = SnapshotWithAttributeCount("3");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(before, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var beside = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture.xml");
            var exported = File.ReadAllText(beside);
            ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(after, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "MAIN" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(exported.Replace(">2</Single>", ">3</Single>"), File.ReadAllText(beside));
        }

        // A member the IDE moved into a folder below its POU, or out of it:
        // sync writes the folder into the pragma line above it, or takes the line out.
        [Fact]
        public void SyncWritesTheFolderTheIdeMovedAMemberIntoAndOutOf()
        {
            var file = Path.Combine(ViewFolder.Of(_root), "PLC_Stabur", "Plc Logic", "Application", "FB_Valve.st");
            var exported = File.ReadAllText(file);
            var inFolder = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            inFolder.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "M_Toggle")).Parent
                .Elements().First(element => (string)element.Attribute("Name") == "Path").Add(new XElement(inFolder.Root.Name.Namespace + "Single", new XAttribute("Type", "string"), "Service members"));
            var snapshot = Path.Combine(_root, "member-folder.xml");
            inFolder.Save(snapshot);
            void Sync(string ide) => ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(ide, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "MAIN" });
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:" + Path.GetFileName(ide)));
            Sync(snapshot);
            Assert.Equal(exported.Replace("METHOD M_Toggle : BOOL", "(* cds-text-sync: Folder=\"Service members\" *)\nMETHOD M_Toggle : BOOL"), File.ReadAllText(file));
            Sync(Path.Combine(Fixture, "snapshot.xml"));
            Assert.Equal(exported, File.ReadAllText(file));
        }

        // The fixture's snapshot with GVL_Fixture's dymmattributecount at *count*, a setting only an .xml beside its .st holds.
        string SnapshotWithAttributeCount(string count)
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            snapshot.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "GVL_Fixture")).Parent
                .Elements().First(element => (string)element.Attribute("Name") == "Object").Add(new XElement(snapshot.Root.Name.Namespace + "Single",
                    new XAttribute("Name", "dymmattributecount"), new XAttribute("Type", "int"), count));
            var path = Path.Combine(_root, "attribute-count-" + count + ".xml");
            snapshot.Save(path);
            return path;
        }

        // Access rights (#79): GVL_Fixture's MetaObject property that names a
        // group, a setting only an .xml beside its .st holds.
        const string AccessProperty = "66e0aa87-603e-4e95-b7ac-da3c4a099b35";
        static readonly string[] FixtureGvl = { "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture" };

        static void SetAccess(XElement entry, string group)
        {
            var properties = entry.Elements().First(element => (string)element.Attribute("Name") == "MetaObject")
                .Elements().First(element => (string)element.Attribute("Name") == "Properties");
            properties.Elements().Where(property => property.Descendants().Any(element => element.Value == AccessProperty && element.Parent?.Name.LocalName == "Key")).Remove();
            if (group == null) return;
            properties.Add(XElement.Parse("<Entry><Key><Single Type=\"System.Guid\">" + AccessProperty + "</Single></Key><Value><Single Type=\"{" + AccessProperty + "}\" Method=\"IArchivable\">"
                + "<Single Name=\"Acl\" Type=\"{19c1c34b-6bfc-4383-8eb0-fa3b6d274388}\" Method=\"IArchivable\"><Dictionary2 Name=\"GroupNameHints\"><Entry><Key><Single Type=\"System.Guid\">24a8c12c-9472-4b2c-94c9-89cc05e4eac4</Single></Key>"
                + "<Value><Single Type=\"string\">" + group + "</Single></Value></Entry></Dictionary2></Single></Single></Value></Entry>"));
        }

        // The fixture's snapshot with the entry of *objectName* edited, saved as *name*.
        string SnapshotWithEntry(string name, Action<XElement> edit, string objectName = "GVL_Fixture")
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"), LoadOptions.PreserveWhitespace);
            edit(EntryOf(snapshot, objectName));
            var path = Path.Combine(_root, name + ".xml");
            snapshot.Save(path);
            return path;
        }

        static XElement EntryOf(XDocument snapshot, string name = "GVL_Fixture") => snapshot.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
            && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == name)).Parent;

        // `objects.export` of the IDE's *entry*, as the agent answers it.
        static IDictionary<string, object> EntryReply(XElement entry, string guid)
        {
            var document = new XDocument(new XElement(entry));
            return new Dictionary<string, object> { { "objects", new List<object> { new Dictionary<string, object>
                { { "guid", guid }, { "meta", AgentExportMember.Of(document, "MetaObject") }, { "object", AgentExportMember.Of(document, "Object") } } } } };
        }

        // A sync folder exported with access for *group* on *objectName*: its settings file.
        string ExportWithAccess(string group, string objectName = "GVL_Fixture")
        {
            var snapshot = SnapshotWithEntry("access-" + group, entry => SetAccess(entry, group), objectName);
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            return Directory.GetFiles(ViewFolder.Of(_root), "*" + objectName + ".xml", SearchOption.AllDirectories).Single();
        }

        string BaseText(string file) => GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/base:" + ExportCommand.Relative(_root, file)));

        [Fact]
        public void Import_sets_the_access_rights_a_text_objects_settings_file_changed()
        {
            var beside = ExportWithAccess("Everyone");
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">Everyone<", ">Operators<"));
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace));
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            IDictionary<string, object> set = null;
            var result = ImportCommand.Execute(ImportCall(new[] { "--save" }, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { set = new Dictionary<string, object>(args); SetAccess(ide, "Operators"); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                if (method == "project.save") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(set);
            Assert.Equal(guid, Convert.ToString(set["guid"]));
            Assert.Equal(new object[] { AccessProperty }, (IEnumerable<object>)set["properties"]);
            Assert.Contains(">Operators<", Convert.ToString(set["xml"]));
            Assert.Equal(guid, NativeValue(Convert.ToString(set["xml"]), "Guid"));
            Assert.Equal(new[] { "GVL_Fixture" }, (IEnumerable<string>)result["updated_settings"]);
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
            Assert.True(Equals(result["saved"], true), Json.Pretty(result));
            Assert.Equal(File.ReadAllText(beside).Trim(), BaseText(beside).Trim());
        }

        [Fact]
        public void Import_takes_the_access_rights_of_a_removed_settings_file_out_of_its_object()
        {
            var beside = ExportWithAccess("Everyone");
            File.Delete(beside);
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace));
            var guid = NativeValue(ide.ToString(), "Guid");
            IDictionary<string, object> set = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl);
                if (method == "objects.export") return EntryReply(ide, "11111111-1111-1111-1111-111111111111");
                if (method == "objects.setproperties") { set = new Dictionary<string, object>(args); SetAccess(ide, null); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString().Replace(guid, "11111111-1111-1111-1111-111111111111"));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(set);
            Assert.False(set.ContainsKey("xml"));
            Assert.Equal(new object[] { AccessProperty }, (IEnumerable<object>)set["properties"]);
            Assert.False(File.Exists(beside));
            Assert.True(File.Exists(Path.ChangeExtension(beside, ".st")));
            Assert.DoesNotContain("GVL_Fixture.xml", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base"));
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
        }

        [Fact]
        public void Import_refuses_a_settings_file_whose_object_field_changed_and_says_what_to_do()
        {
            var view = ViewFolder.Of(_root);
            var withSettings = SnapshotWithAttributeCount("2");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(withSettings, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var beside = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture.xml");
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">2</Single>", ">3</Single>"));
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                throw new InvalidOperationException("unexpected agent call " + method);
            })));
            Assert.Contains("the field dymmattributecount of its object differs from the IDE's", failure.Message);
            Assert.Contains("make that change in the IDE, or undo it on disk", failure.Message);
        }

        // The IDE deleted the object; --force makes it again from its .st and
        // gives it the access rights its .xml holds, the file then naming the new guid.
        [Fact]
        public void Force_makes_a_text_object_the_IDE_deleted_again_with_the_access_rights_of_its_settings_file()
        {
            var view = ViewFolder.Of(_root);
            var beside = ExportWithAccess("Everyone");
            var without = SnapshotWithEntry("ide-without-gvl", entry => entry.Remove());
            const string made = "22222222-2222-2222-2222-222222222222";
            var created = EntryOf(XDocument.Load(Path.Combine(Fixture, "snapshot.xml"), LoadOptions.PreserveWhitespace));
            var old = NativeValue(created.ToString(), "Guid");
            created = XElement.Parse(created.ToString().Replace(old, made), LoadOptions.PreserveWhitespace);
            var gvl = StViewReader.Read(view).Objects.Single(item => item.Path.Last() == "GVL_Fixture");
            var tree = ViewTree(view);
            IDictionary<string, object> Find(IDictionary<string, object> node, string name) => Equals(node["name"], name) ? node
                : ((IList<IDictionary<string, object>>)node["children"]).Select(child => Find(child, name)).FirstOrDefault(found => found != null);
            var application = Find(tree, "Application");
            ((IList<IDictionary<string, object>>)application["children"]).Remove(Find(tree, "GVL_Fixture"));
            IDictionary<string, object> set = null;
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return tree;
                if (method == "project.export")
                {
                    if (args.ContainsKey("guids")) return SnapshotReply(args, created.ToString());
                    File.Copy(without, Convert.ToString(args["path"]), true);
                    return new Dictionary<string, object>();
                }
                if (method == "objects.create") return new Dictionary<string, object> { { "guid", made } };
                if (method == "objects.settext" || method == "objects.setfield") return new Dictionary<string, object>();
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new List<object> { new Dictionary<string, object>
                    { { "guid", made }, { "declaration", Strip(gvl.Declaration) }, { "implementation", gvl.Implementation } } } } };
                if (method == "objects.export") return EntryReply(created, made);
                if (method == "objects.setproperties") { set = new Dictionary<string, object>(args); SetAccess(created, "Everyone"); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.True(set != null, string.Join(", ", calls) + "\n" + Json.Pretty(result));
            Assert.Equal(made, Convert.ToString(set["guid"]));
            Assert.Equal(new object[] { AccessProperty }, (IEnumerable<object>)set["properties"]);
            Assert.True(calls.IndexOf("objects.create") < calls.IndexOf("objects.setproperties"));
            Assert.Equal(made, NativeValue(File.ReadAllText(beside), "Guid"));
            Assert.Contains(">Everyone<", File.ReadAllText(beside));
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
        }

        // A member's settings are Owner.Member.xml, with no .st of their own:
        // the member gets them, and the file stays its settings.
        [Fact]
        public void Import_sets_the_access_rights_of_a_member_from_its_owners_settings_file()
        {
            var beside = ExportWithAccess("Everyone", "M_Toggle");
            Assert.Equal("FB_Valve.M_Toggle.xml", Path.GetFileName(beside));
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">Everyone<", ">Operators<"));
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace), "M_Toggle");
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            IDictionary<string, object> set = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(new[] { "PLC_Stabur", "Plc Logic", "Application", "FB_Valve", "M_Toggle" }, beside);
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { set = new Dictionary<string, object>(args); SetAccess(ide, "Operators"); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.NotNull(set);
            Assert.Equal(guid, Convert.ToString(set["guid"]));
            Assert.Equal(new[] { "M_Toggle" }, ((IEnumerable<string>)result["updated_settings"]).Select(name => name.Split('.').Last()));
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
            Assert.Contains(">Operators<", File.ReadAllText(beside));
            Assert.DoesNotContain("METHOD", File.ReadAllText(beside));
        }

        // Access rights copied from another kind's settings file (a GVL's
        // Modify right onto a method): the IDE takes them under the ids of its
        // own kind, so they stay unapplied, and the answer names the ids the
        // IDE replaced and says that rights are per object kind, once, as the
        // cause on the object's text line.
        [Fact]
        public void Import_names_the_right_ids_the_IDE_replaced_in_access_rights_copied_from_another_object_kind()
        {
            const string gvlModify = "56f7c75b-4922-4763-9318-4fc3e546a74d", methodModify = "7a62cda8-f58d-4e0e-a1f7-d11bc1cc06b0";
            var beside = ExportWithAccess("Everyone", "M_Toggle");
            var copied = XElement.Parse(File.ReadAllText(beside), LoadOptions.PreserveWhitespace);
            SetModifyRight(copied, gvlModify);
            File.WriteAllText(beside, copied.ToString(SaveOptions.DisableFormatting));
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace), "M_Toggle");
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(new[] { "PLC_Stabur", "Plc Logic", "Application", "FB_Valve", "M_Toggle" }, beside);
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { SetModifyRight(ide, methodModify); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var miss = ((IEnumerable<object>)result["unapplied_objects"]).Cast<IDictionary<string, object>>().SingleOrDefault();
            Assert.True(miss != null, Json.Pretty(result));
            var error = Convert.ToString(miss["error"]);
            Assert.Contains(AccessProperty, error);
            Assert.Contains("Modify " + gvlModify + " as " + methodModify, error);
            Assert.Contains("per object kind", error);
            var details = ImportCommand.Build(result).Details;
            Assert.Single(details, line => line.StartsWith("unapplied FB_Valve.M_Toggle: ", StringComparison.Ordinal)
                && line.Contains("Modify " + gvlModify + " as " + methodModify, StringComparison.Ordinal));
            Assert.Single(details, line => line.Contains(gvlModify, StringComparison.Ordinal));
            Assert.DoesNotContain(details, line => line.Contains("read back", StringComparison.Ordinal));
        }

        // *entry*'s access rights: Everyone may Modify, under the right id *right*, as CODESYS writes them.
        static void SetModifyRight(XElement entry, string right)
        {
            SetAccess(entry, null);
            entry.Elements().First(element => (string)element.Attribute("Name") == "MetaObject").Elements().First(element => (string)element.Attribute("Name") == "Properties")
                .Add(XElement.Parse("<Entry><Key><Single Type=\"System.Guid\">" + AccessProperty + "</Single></Key><Value><Single Type=\"{" + AccessProperty + "}\" Method=\"IArchivable\">"
                    + "<Dictionary2 Name=\"VerbToPermissionId\"><Entry><Key><Single Type=\"string\">Modify</Single></Key><Value><Single Type=\"System.Guid\">" + right + "</Single></Value></Entry></Dictionary2>"
                    + "<Single Name=\"Acl\" Type=\"{19c1c34b-6bfc-4383-8eb0-fa3b6d274388}\" Method=\"IArchivable\"><Dictionary2 Name=\"GroupNameHints\"><Entry><Key><Single Type=\"System.Guid\">24a8c12c-9472-4b2c-94c9-89cc05e4eac4</Single></Key>"
                    + "<Value><Single Type=\"string\">Everyone</Single></Value></Entry></Dictionary2><Dictionary2 Name=\"AclEntries\"><Entry><Key><Single Type=\"System.Guid\">24a8c12c-9472-4b2c-94c9-89cc05e4eac4</Single></Key>"
                    + "<Value><Single Type=\"{b7f5d57c-9feb-4ddf-991d-1076f52ec9a8}\" Method=\"IArchivable\"><Dictionary2 Name=\"Permissions\"><Entry><Key><Single Type=\"System.Guid\">" + right + "</Single></Key>"
                    + "<Value><Single Type=\"bool\">True</Single></Value></Entry></Dictionary2></Single></Value></Entry></Dictionary2></Single></Single></Value></Entry>"));
        }

        // Both sides gave the same group's name another value: a conflict, nothing written.
        [Fact]
        public void Access_rights_both_sides_changed_are_a_conflict()
        {
            var beside = ExportWithAccess("Everyone");
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">Everyone<", ">Admins<"));
            var ide = SnapshotWithEntry("access-ide", entry => SetAccess(entry, "Operators"));
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                if (method == "project.export") { File.Copy(ide, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            var conflict = Assert.Single((IEnumerable<IDictionary<string, object>>)result["conflicts"]);
            Assert.EndsWith("GVL_Fixture.xml", Convert.ToString(conflict["path"]));
            Assert.Contains(">Admins<", File.ReadAllText(beside));
        }

        // FB_Valve's *member* (its accessors with it) in the folders *folders*
        // below FB_Valve, *objectName* with access for Everyone: the fixture's
        // snapshot so, saved as *name*.
        string SnapshotInValveFolder(string name, string member, string[] folders, string objectName)
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"), LoadOptions.PreserveWhitespace);
            foreach (var path in snapshot.Descendants().Where(element => element.Name.LocalName == "Array" && (string)element.Attribute("Name") == "Path").ToList())
            {
                var segments = path.Elements().ToList();
                var valve = segments.FindIndex(segment => segment.Value == "FB_Valve");
                if (valve < 0) continue;
                var below = valve + 1 < segments.Count ? segments[valve + 1].Value : NativeValue(path.Parent.ToString(), "Name");
                if (below == member) segments[valve].AddAfterSelf(folders.Select(folder => new XElement(segments[valve].Name, new XAttribute("Type", "string"), folder)));
            }
            SetAccess(EntryOf(snapshot, objectName), "Everyone");
            var file = Path.Combine(_root, name + ".xml");
            snapshot.Save(file);
            return file;
        }

        // The node of *path* in *tree*.
        static IDictionary<string, object> NodeAt(IDictionary<string, object> tree, IEnumerable<string> path) =>
            path.Aggregate(tree, (node, name) => ((IList<IDictionary<string, object>>)node["children"]).Single(child => Equals(child["name"], name)));

        // A member in a folder below its POU has its settings in
        // Owner.Folder.Member.xml (an accessor in Owner.Folder.Property.Get.xml),
        // the folder in the name, while its object's key leaves the folder out.
        [Theory]
        [InlineData("M_Toggle", "M_Toggle", "Service members", "FB_Valve.Service members.M_Toggle.xml")]
        [InlineData("M_Toggle", "M_Toggle", "Service/v1.0", "FB_Valve.Service.v1.0.M_Toggle.xml")]
        [InlineData("P_Open", "Get", "Service", "FB_Valve.Service.P_Open.Get.xml")]
        public void Import_sets_the_access_rights_of_a_member_in_a_folder_below_its_pou(string member, string objectName, string folders, string fileName)
        {
            var view = ViewFolder.Of(_root);
            var snapshot = SnapshotInValveFolder("in-folder", member, folders.Split('/'), objectName);
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var beside = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", fileName);
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">Everyone<", ">Operators<"));
            var ide = EntryOf(XDocument.Load(snapshot, LoadOptions.PreserveWhitespace), objectName);
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            var tree = ViewTree(view);
            NodeAt(tree, StViewReader.Read(view).Objects.Single(item => item.Path.Last() == objectName && item.Path.Contains("FB_Valve")).Path)["guid"] = guid;
            IDictionary<string, object> set = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return tree;
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { set = new Dictionary<string, object>(args); SetAccess(ide, "Operators"); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(set != null, Json.Pretty(result));
            Assert.Equal(guid, Convert.ToString(set["guid"]));
            Assert.Equal(new object[] { AccessProperty }, (IEnumerable<object>)set["properties"]);
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
            Assert.Contains(">Operators<", File.ReadAllText(beside));
        }

        // A POU renamed on disk takes its members along, each keeping its guid:
        // a member's settings file, renamed with it, reaches it by its new key.
        [Fact]
        public void Import_sets_the_access_rights_of_a_member_of_a_renamed_pou()
        {
            var view = ViewFolder.Of(_root);
            var beside = ExportWithAccess("Everyone", "M_Toggle");
            var folder = Path.GetDirectoryName(beside);
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            var tree = ViewTree(view);
            NodeAt(tree, new[] { "PLC_Stabur", "Plc Logic", "Application", "FB_Valve", "M_Toggle" })["guid"] = guid;
            File.WriteAllText(Path.Combine(folder, "FB_Gate.st"), File.ReadAllText(Path.Combine(folder, "FB_Valve.st")).Replace("FB_Valve", "FB_Gate"));
            File.Delete(Path.Combine(folder, "FB_Valve.st"));
            File.WriteAllText(Path.Combine(folder, "FB_Gate.M_Toggle.xml"), File.ReadAllText(beside).Replace(">Everyone<", ">Operators<"));
            File.Delete(beside);
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace), "M_Toggle");
            var written = new Dictionary<string, IDictionary<string, object>>();
            IDictionary<string, object> set = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return tree;
                if (method == "objects.rename") return new Dictionary<string, object>();
                if (method == "objects.settext") { written[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", written.Values.Cast<object>().ToList() } };
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { set = new Dictionary<string, object>(args); SetAccess(ide, "Operators"); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(set != null, Json.Pretty(result));
            Assert.Equal(guid, Convert.ToString(set["guid"]));
            Assert.Contains(">Operators<", Convert.ToString(set["xml"]));
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
        }

        // The settings file of a member of a POU renamed on disk, renamed with
        // it, sets a field of the member's object, which a property write
        // cannot carry: the import names the file as not taken and leaves the
        // disk's edit in it, as for an object it makes.
        [Fact]
        public void Import_names_a_field_of_a_renamed_pous_member_its_settings_file_cannot_carry()
        {
            var view = ViewFolder.Of(_root);
            var beside = ExportWithAccess("Everyone", "M_Toggle");
            var folder = Path.GetDirectoryName(beside);
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            var tree = ViewTree(view);
            NodeAt(tree, new[] { "PLC_Stabur", "Plc Logic", "Application", "FB_Valve", "M_Toggle" })["guid"] = guid;
            File.WriteAllText(Path.Combine(folder, "FB_Gate.st"), File.ReadAllText(Path.Combine(folder, "FB_Valve.st")).Replace("FB_Valve", "FB_Gate"));
            File.Delete(Path.Combine(folder, "FB_Valve.st"));
            var settings = XDocument.Load(beside, LoadOptions.PreserveWhitespace);
            var body = settings.Root.Elements().Single(element => (string)element.Attribute("Name") == "Object");
            body.Add(new XElement(body.Name.Namespace + "Single", new XAttribute("Name", "dymmattributecount"), new XAttribute("Type", "int"), "2"));
            var renamed = Path.Combine(folder, "FB_Gate.M_Toggle.xml");
            File.WriteAllText(renamed, settings.Root.ToString(SaveOptions.DisableFormatting).Replace(">Everyone<", ">Operators<"));
            File.Delete(beside);
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace), "M_Toggle");
            var written = new Dictionary<string, IDictionary<string, object>>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return tree;
                if (method == "objects.rename") return new Dictionary<string, object>();
                if (method == "objects.settext") { written[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", written.Values.Cast<object>().ToList() } };
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { SetAccess(ide, "Operators"); return new Dictionary<string, object>(); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var miss = ((IEnumerable<object>)result["unapplied_objects"]).Cast<IDictionary<string, object>>().SingleOrDefault();
            Assert.True(miss != null, Json.Pretty(result));
            Assert.Contains("dymmattributecount", Convert.ToString(miss["error"]));
            Assert.Contains("dymmattributecount", File.ReadAllText(renamed));
        }

        // The text and its settings file both go on disk: the object goes, and
        // the file leaves the sync base with it, or a later sync would bring it back.
        [Fact]
        public void A_settings_file_removed_with_its_text_leaves_the_sync_base()
        {
            var beside = ExportWithAccess("Everyone");
            File.Delete(beside);
            File.Delete(Path.ChangeExtension(beside, ".st"));
            var deleted = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl);
                if (method == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Single(deleted);
            var baseFiles = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base");
            Assert.DoesNotContain("GVL_Fixture.st", baseFiles);
            Assert.True(!baseFiles.Contains("GVL_Fixture.xml"), Json.Pretty(result));
        }

        // The IDE changed the settings of an object whose text and settings file
        // went on disk: deleting the object loses that edit, so the import
        // refuses, as for a text the IDE changed, until --force deletes it.
        [Fact]
        public void Import_deletes_an_object_whose_settings_the_IDE_changed_only_with_force()
        {
            var beside = ExportWithAccess("Everyone");
            File.Delete(beside);
            File.Delete(Path.ChangeExtension(beside, ".st"));
            var ide = SnapshotWithEntry("access-ide", entry => SetAccess(entry, "Operators"));
            var deleted = new List<string>();
            Func<string, IDictionary<string, object>, IDictionary<string, object>> fake = (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl);
                if (method == "project.export") { File.Copy(ide, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            };
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, fake, ideStamp: "session:changed")));
            Assert.Contains("GVL_Fixture.xml", failure.Message);
            Assert.Contains("cts import --force", failure.Message);
            Assert.Empty(deleted);
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, fake, ideStamp: "session:changed"));
            Assert.Single(deleted);
            Assert.DoesNotContain("GVL_Fixture.xml", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base"));
            Assert.Contains(">Operators<", GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/overwritten:" + ExportCommand.Relative(_root, beside))));
        }

        // The disk deleted the text of an object whose settings the IDE then
        // gave access rights (no settings file before) or changed (the file
        // left on disk): deleting the object loses that edit, so the import
        // refuses, as for a text the IDE changed, and deletes nothing.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Import_does_not_delete_an_object_whose_text_went_on_disk_while_the_IDE_changed_its_settings(bool fileStays)
        {
            var text = Path.Combine(ViewFolder.Of(_root), "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture.st");
            if (fileStays) ExportWithAccess("Everyone");
            Assert.Equal(fileStays, File.Exists(Path.ChangeExtension(text, ".xml")));
            File.Delete(text);
            var ide = SnapshotWithEntry("access-ide", entry => SetAccess(entry, "Operators"));
            var deleted = new List<string>();
            Func<string, IDictionary<string, object>, IDictionary<string, object>> fake = (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl);
                if (method == "project.export") { File.Copy(ide, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            };
            var failure = Assert.Throws<CliFailure>(() => ImportCommand.Execute(ImportCall(null, fake, ideStamp: "session:changed")));
            Assert.Contains("GVL_Fixture.xml", failure.Message);
            Assert.Empty(deleted);
            if (fileStays) return;
            Assert.Contains("cts import --force", failure.Message);
            ImportCommand.Execute(ImportCall(new[] { "--force" }, fake, ideStamp: "session:changed"));
            Assert.Single(deleted);
            Assert.Contains(">Operators<", GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/overwritten:" + ExportCommand.Relative(_root, Path.ChangeExtension(text, ".xml")))));
        }

        // The IDE deleted a text object whose settings file the disk changed;
        // --take ide settles that file by the IDE's side, which has none.
        [Fact]
        public void Taking_the_IDE_side_of_the_settings_of_an_object_the_IDE_deleted_removes_the_file()
        {
            var view = ViewFolder.Of(_root);
            var beside = ExportWithAccess("Everyone");
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">Everyone<", ">Admins<"));
            var without = SnapshotWithEntry("ide-without-gvl", entry => entry.Remove());
            var tree = ViewTree(view);
            var application = NodeAt(tree, new[] { "PLC_Stabur", "Plc Logic", "Application" });
            ((IList<IDictionary<string, object>>)application["children"]).Remove(NodeAt(application, new[] { "GVL_Fixture" }));
            var result = ImportCommand.Execute(ImportCall(new[] { "--take", "ide" }, (method, args) =>
            {
                if (method == "project.tree") return tree;
                if (method == "project.export")
                {
                    if (args.ContainsKey("guids")) return SnapshotReply(args);
                    File.Copy(without, Convert.ToString(args["path"]), true);
                    return new Dictionary<string, object>();
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.False(File.Exists(beside), Json.Pretty(result));
            Assert.True(File.Exists(Path.ChangeExtension(beside, ".st")));
            Assert.DoesNotContain("GVL_Fixture.xml", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base"));
        }

        // Both sides changed the access rights of an object the IDE still has,
        // its entry without a Timestamp, so the plan knows no guid for its
        // settings file: --take ide finds the object by its place and writes
        // the IDE's settings to the file instead of removing it.
        [Fact]
        public void Taking_the_IDE_side_of_settings_writes_them_for_an_object_without_a_timestamp()
        {
            var beside = ExportWithAccess("Everyone");
            File.WriteAllText(beside, File.ReadAllText(beside).Replace(">Everyone<", ">Admins<"));
            var ide = SnapshotWithEntry("access-ide-unstamped", entry =>
            {
                SetAccess(entry, "Operators");
                entry.Descendants().Single(element => (string)element.Attribute("Name") == "Timestamp").Remove();
            });
            var entry = EntryOf(XDocument.Load(ide, LoadOptions.PreserveWhitespace)).ToString();
            var result = ImportCommand.Execute(ImportCall(new[] { "--take", "ide" }, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                if (method == "project.export")
                {
                    if (args.ContainsKey("guids")) return SnapshotReply(args, entry);
                    File.Copy(ide, Convert.ToString(args["path"]), true);
                    return new Dictionary<string, object>();
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.True(File.Exists(beside), Json.Pretty(result));
            Assert.Contains(">Operators<", File.ReadAllText(beside));
            Assert.Contains(">Operators<", BaseText(beside));
        }

        // A folder *name* (guid *guid*) below the object of *parent* at *path*,
        // as the snapshot holds one: *member*'s entry made a folder's.
        static XElement FolderBelow(XElement member, string name, string guid, string parent, IEnumerable<string> path)
        {
            var folder = new XElement(member);
            var meta = folder.Elements().First(element => (string)element.Attribute("Name") == "MetaObject");
            foreach (var field in meta.Elements().ToList())
            {
                var fieldName = (string)field.Attribute("Name");
                if (fieldName == "Guid") field.Value = guid;
                else if (fieldName == "ParentGuid") field.Value = parent;
                else if (fieldName == "Name") field.Value = name;
                else if (fieldName == "TypeGuid") field.Value = ObjectKinds.FolderType;
                else if (fieldName == "Properties") field.RemoveNodes();
                else if (fieldName == "EmbeddedTypeGuids") field.ReplaceWith(new XElement(field.Name.Namespace + "Null", new XAttribute("Name", "EmbeddedTypeGuids")));
            }
            var body = folder.Elements().First(element => (string)element.Attribute("Name") == "Object");
            body.ReplaceWith(new XElement(body.Name, new XAttribute("Name", "Object"), new XAttribute("Type", "{" + ObjectKinds.FolderType + "}"), new XAttribute("Method", "IArchivable")));
            folder.Elements().First(element => (string)element.Attribute("Name") == "ParentSVNodeGuid").Value = parent;
            var segments = folder.Elements().First(element => (string)element.Attribute("Name") == "Path");
            var segment = segments.Elements().First();
            segments.ReplaceNodes(path.Select(part => new XElement(segment.Name, new XAttribute("Type", "string"), part)));
            return folder;
        }

        // FB_Valve holds a folder Service with a folder M_Toggle in it, which
        // export writes as FB_Valve.Service.M_Toggle.xml, and a method M_Toggle
        // with access rights in FB_Valve.M_Toggle.xml.  The folder's file is
        // the folder's, not the method's settings: removing it leaves the
        // method's access rights as they are.
        [Fact]
        public void A_folder_below_a_pou_named_as_a_member_of_it_is_not_that_members_settings()
        {
            var view = ViewFolder.Of(_root);
            var service = "f0000000-0000-0000-0000-000000000001";
            var snapshot = SnapshotWithEntry("folder-named-as-member", entry =>
            {
                SetAccess(entry, "Everyone");
                var valve = entry.Elements().First(element => (string)element.Attribute("Name") == "ParentSVNodeGuid").Value;
                var path = entry.Elements().First(element => (string)element.Attribute("Name") == "Path").Elements().Select(segment => segment.Value).ToList();
                entry.AddAfterSelf(FolderBelow(entry, "Service", service, valve, path),
                    FolderBelow(entry, "M_Toggle", "f0000000-0000-0000-0000-000000000002", service, path.Concat(new[] { "Service" })));
            }, "M_Toggle");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var directory = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application");
            var folderFile = Path.Combine(directory, "FB_Valve.Service.M_Toggle.xml");
            Assert.True(File.Exists(folderFile), string.Join(", ", Directory.GetFiles(directory).Select(Path.GetFileName)));
            Assert.True(File.Exists(Path.Combine(directory, "FB_Valve.M_Toggle.xml")));
            File.Delete(folderFile);
            var toggle = EntryOf(XDocument.Load(snapshot, LoadOptions.PreserveWhitespace), "M_Toggle");
            var calls = new List<string>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return ViewTree(view);
                if (method == "project.export") { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "objects.export") return EntryReply(toggle, Convert.ToString(((IEnumerable<object>)args["guids"]).Single()));
                if (method == "objects.setproperties") return new Dictionary<string, object>();
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.DoesNotContain("objects.setproperties", calls);
            Assert.Contains(">Everyone<", File.ReadAllText(Path.Combine(directory, "FB_Valve.M_Toggle.xml")));
        }

        // A build property with an Undefines entry, a field the pragma cannot
        // say, and ExcludeFromBuild *exclude* (none for null).
        static XElement BuildProperty(string undefine, string exclude) => XElement.Parse("<Entry><Key><Single Type=\"System.Guid\">" + StPragma.BuildProperty + "</Single></Key>"
            + "<Value><Single Type=\"{" + StPragma.BuildProperty + "}\" Method=\"IArchivable\"><Single Name=\"MemoryReserveForOnlineChange\" Type=\"int\">0</Single>"
            + (exclude == null ? "" : "<Single Name=\"ExcludeFromBuild\" Type=\"bool\">" + exclude + "</Single>")
            + "<Single Name=\"External\" Type=\"bool\">False</Single><Single Name=\"EnableSystemCall\" Type=\"bool\">False</Single>"
            + "<Single Name=\"CompilerDefines\" Type=\"string\"></Single><Single Name=\"LinkAlways\" Type=\"bool\">False</Single>"
            + "<Array Name=\"Undefines\" Type=\"string\"><Single Type=\"string\">" + undefine + "</Single></Array></Single></Value></Entry>");

        static XElement PropertiesOf(XElement entry) => entry.Elements().First(element => (string)element.Attribute("Name") == "MetaObject")
            .Elements().First(element => (string)element.Attribute("Name") == "Properties");

        // The fields of a build property in the order CODESYS exports them.
        static readonly string[] BuildOrder = { "MemoryReserveForOnlineChange", "ExcludeFromBuild", "External", "EnableSystemCall", "CompilerDefines", "LinkAlways", "Undefines" };

        // `objects.setproperties` as the agent does it: the object takes the
        // properties of the entry it is given, and its export writes a build
        // property's fields in CODESYS's order, whatever order they came in.
        static IDictionary<string, object> SetProperties(XElement ide, IDictionary<string, object> args)
        {
            var properties = new XElement(PropertiesOf(XElement.Parse(Convert.ToString(args["xml"]))));
            foreach (var build in properties.Descendants().Where(element => (string)element.Attribute("Type") == "{" + StPragma.BuildProperty + "}").ToList())
                build.ReplaceNodes(build.Elements().OrderBy(field => Array.IndexOf(BuildOrder, (string)field.Attribute("Name"))).Select(field => new XElement(field)).ToList());
            PropertiesOf(ide).ReplaceWith(properties);
            return new Dictionary<string, object>();
        }

        // The settings file brings a build field the pragma cannot say and an
        // ExcludeFromBuild its text does not say: the text's word goes in,
        // though the IDE's object has no build property to take it from.
        [Fact]
        public void Import_gives_a_build_flag_the_text_does_not_say_its_default_when_the_IDE_object_has_no_build_property()
        {
            var beside = ExportWithAccess("Everyone");
            var file = XDocument.Load(beside, LoadOptions.PreserveWhitespace);
            PropertiesOf(file.Root).Add(BuildProperty("X", "True"));
            File.WriteAllText(beside, file.Root.ToString(SaveOptions.DisableFormatting));
            var ide = EntryOf(XDocument.Load(Path.Combine(_root, "access-Everyone.xml"), LoadOptions.PreserveWhitespace));
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            string sent = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { sent = Convert.ToString(args["xml"]); return SetProperties(ide, args); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(sent != null, Json.Pretty(result));
            Assert.Contains("<Single Name=\"ExcludeFromBuild\" Type=\"bool\">False</Single>", sent);
            Assert.Contains(">X<", sent);
        }

        // The settings file's build property lacks a field the pragma says (an
        // export of another CODESYS version, a hand edit): the value the text
        // just set goes along with the file's other build fields.
        [Fact]
        public void Import_keeps_a_build_flag_the_text_sets_when_the_settings_file_lacks_it()
        {
            var view = ViewFolder.Of(_root);
            var snapshot = SnapshotWithEntry("build", entry => PropertiesOf(entry).Add(BuildProperty("X", "False")));
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var beside = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture.xml");
            var text = Path.ChangeExtension(beside, ".st");
            File.WriteAllText(text, "(* cds-text-sync: ExcludeFromBuild *)\n" + File.ReadAllText(text));
            var file = XDocument.Load(beside, LoadOptions.PreserveWhitespace);
            file.Root.Descendants().Single(element => (string)element.Attribute("Name") == "ExcludeFromBuild").Remove();
            File.WriteAllText(beside, file.Root.ToString(SaveOptions.DisableFormatting).Replace(">X<", ">Y<"));
            var ide = EntryOf(XDocument.Load(snapshot, LoadOptions.PreserveWhitespace));
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            IDictionary<string, object> current = new Dictionary<string, object>();
            string sent = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { current } } };
                if (method == "objects.setfield")
                {
                    ide.Descendants().Single(element => (string)element.Attribute("Name") == Convert.ToString(args["path"])).Value = Convert.ToString(args["value"]);
                    return new Dictionary<string, object>();
                }
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { sent = Convert.ToString(args["xml"]); return SetProperties(ide, args); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(sent != null, Json.Pretty(result));
            Assert.Contains(">Y<", sent);
            Assert.Contains("<Single Name=\"ExcludeFromBuild\" Type=\"bool\">True</Single>", sent);
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
        }

        // The IDE's compiler defines hold a quote, which the pragma cannot say,
        // so the settings file holds them, and the disk edits them there to a
        // value the pragma could say: the file's value goes to the IDE, as the
        // text, which never said the IDE's, says nothing of them.
        [Fact]
        public void Import_sets_compiler_defines_the_settings_file_changed_from_a_value_the_pragma_cannot_say()
        {
            var view = ViewFolder.Of(_root);
            var snapshot = SnapshotWithEntry("defines", entry =>
            {
                var build = BuildProperty("X", "False");
                build.Descendants().Single(element => (string)element.Attribute("Name") == "CompilerDefines").Value = "BAR=\"1\"";
                PropertiesOf(entry).Add(build);
            });
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(snapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            var beside = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "GVL_Fixture.xml");
            Assert.DoesNotContain("CompilerDefines", File.ReadAllText(Path.ChangeExtension(beside, ".st")));
            var file = XDocument.Load(beside, LoadOptions.PreserveWhitespace);
            file.Root.Descendants().Single(element => (string)element.Attribute("Name") == "CompilerDefines").Value = "FOO";
            File.WriteAllText(beside, file.Root.ToString(SaveOptions.DisableFormatting));
            var ide = EntryOf(XDocument.Load(snapshot, LoadOptions.PreserveWhitespace));
            var guid = NativeValue(File.ReadAllText(beside), "Guid");
            string sent = null;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(FixtureGvl, beside);
                if (method == "objects.export") return EntryReply(ide, guid);
                if (method == "objects.setproperties") { sent = Convert.ToString(args["xml"]); return SetProperties(ide, args); }
                if (method == "project.export") return SnapshotReply(args, ide.ToString());
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(sent != null, Json.Pretty(result));
            Assert.Contains("<Single Name=\"CompilerDefines\" Type=\"string\">FOO</Single>", sent);
            Assert.True(!((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>().Any(), Json.Pretty(result));
            Assert.Contains(">FOO<", File.ReadAllText(beside));
        }

        [Fact]
        public void SyncTakesAMethodTheIdeDeletedOutOfItsPouFile()
        {
            var file = Path.Combine(ViewFolder.Of(_root), "PLC_Stabur", "Plc Logic", "Application", "FB_Logger.st");
            Assert.Contains("METHOD LogADDLong", File.ReadAllText(file));
            var result = ImportCommand.Execute(SyncCall(null, IdeWithout("LogADDLong"), ideStamp: "session:changed"));
            Assert.DoesNotContain("METHOD LogADDLong", File.ReadAllText(file));
            Assert.Contains("FUNCTION_BLOCK FB_Logger", File.ReadAllText(file));
            Assert.Contains("LogADDLong", ((IEnumerable<object>)result["ide_removed"]).Cast<string>());
        }

        // An IDE that has the fixture's objects but *name*.
        Func<string, IDictionary<string, object>, IDictionary<string, object>> IdeWithout(string name)
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            snapshot.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == name)).Parent.Remove();
            var snapshotPath = Path.Combine(_root, "ide-without.xml");
            snapshot.Save(snapshotPath);
            return (method, args) =>
            {
                if (method == "project.export") { File.Copy(snapshotPath, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(new[] { "MAIN" });
                throw new InvalidOperationException("unexpected agent call " + method);
            };
        }

        [Fact]
        public void SyncWritesAnIdeNewGlobalVariableListToItsExportPath()
        {
            var view = ViewFolder.Of(_root);
            var original = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var sourceMeta = original.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "GVL_Bench"));
            var clone = new XElement(sourceMeta.Parent);
            clone.Descendants().First(element => (string)element.Attribute("Name") == "Guid").Value = "22222222-2222-2222-2222-222222222222";
            clone.Descendants().First(element => (string)element.Attribute("Name") == "Name").Value = "GVL_OnlyIde";
            sourceMeta.Parent.Parent.Add(clone);
            var snapshotPath = Path.Combine(_root, "ide-new-gvl.xml");
            original.Save(snapshotPath);
            var relative = "PLC_Stabur/Plc Logic/Application/GVL_OnlyIde.st";
            var tree = Tree(relative.Substring(0, relative.Length - 3).Split('/'));
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(snapshotPath, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return tree;
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.True(File.Exists(Path.Combine(view, relative.Replace('/', Path.DirectorySeparatorChar))));
            Assert.Contains("PLC_Stabur/Plc Logic/Application/GVL_OnlyIde", ((IEnumerable<object>)result["to_disk"]).Cast<string>());
        }

        // A header may carry modifiers ("METHOD PRIVATE Run"); an abstract method
        // made with the IDE's Abstract box is a type of its own with no body (#76).
        [Theory]
        [InlineData("METHOD LogIDEOnly", false)]
        [InlineData("METHOD PRIVATE LogIDEOnly", false)]
        [InlineData("METHOD ABSTRACT LogIDEOnly", true)]
        public void SyncWritesAnIdeNewMethodIntoItsPouFile(string header, bool abstractType)
        {
            var view = ViewFolder.Of(_root);
            var existing = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "FB_Logger.st");
            var originalBytes = File.ReadAllBytes(existing);
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            var sourceMeta = snapshot.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "LogADDLong"));
            var clone = new XElement(sourceMeta.Parent);
            clone.Descendants().First(element => (string)element.Attribute("Name") == "Guid").Value = "33333333-3333-3333-3333-333333333333";
            clone.Descendants().First(element => (string)element.Attribute("Name") == "Name").Value = "LogIDEOnly";
            foreach (var text in clone.Descendants().Where(element => (string)element.Attribute("Name") == "TextBlobForSerialisation"))
                text.Value = text.Value.Replace("METHOD LogADDLong", header).Replace("LogADDLong", "LogIDEOnly");
            if (abstractType)
            {
                const string abstractMethod = "62ebfd1c-d342-43e5-8efb-f22b6d8e4a04";
                clone.Descendants().First(element => (string)element.Attribute("Name") == "TypeGuid").Value = abstractMethod;
                var body = clone.Descendants().First(element => (string)element.Attribute("Name") == "Object");
                body.SetAttributeValue("Type", "{" + abstractMethod + "}");
                body.Elements().Single(element => (string)element.Attribute("Name") == "Implementation").Remove();
            }
            sourceMeta.Parent.Parent.Add(clone);
            var snapshotPath = Path.Combine(_root, "ide-new-method.xml");
            snapshot.Save(snapshotPath);
            var relative = "PLC_Stabur/Plc Logic/Application/FB_Logger.st";
            var methodPath = "PLC_Stabur/Plc Logic/Application/FB_Logger/LogIDEOnly";
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(snapshotPath, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(methodPath.Split('/'));
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            var file = Path.Combine(view, relative.Replace('/', Path.DirectorySeparatorChar));
            Assert.Contains(header, File.ReadAllText(file));
            Assert.Equal(originalBytes, File.ReadAllBytes(file).Take(originalBytes.Length));
            // Laid out as the export joins blocks: one blank line before it, a newline after it.
            var added = File.ReadAllText(file).Substring(System.Text.Encoding.UTF8.GetString(originalBytes).Length);
            Assert.StartsWith("\n" + header, added);
            Assert.EndsWith("END_METHOD\n", added);
            Assert.Contains(methodPath, ((IEnumerable<object>)result["to_disk"]).Cast<string>());
        }

        // An accessor the IDE added to a property the file holds goes into that
        // property, where the export writes it, not after the file's last block.
        [Theory]
        [InlineData("Get")]
        [InlineData("Set")]
        public void SyncWritesAnIdeNewAccessorIntoItsProperty(string accessor)
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "FB_Valve.st");
            var exported = File.ReadAllText(file);
            var before = SnapshotWithout(accessor, "86ef565f-8a12-49c4-af5a-19efc90edbeb");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(before, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            Assert.DoesNotContain(accessor.ToUpperInvariant() + "\n", File.ReadAllText(file));
            var accessorPath = "PLC_Stabur/Plc Logic/Application/FB_Valve/P_Open/" + accessor;
            var result = ImportCommand.Execute(SyncCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(accessorPath.Split('/'));
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(exported, File.ReadAllText(file));
            Assert.Contains(accessorPath, ((IEnumerable<object>)result["to_disk"]).Cast<string>());
        }

        [Fact]
        public void SyncTakeIdeWritesTheIdeSideOfAnOverlapToDisk()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            var result = ImportCommand.Execute(SyncCall(new[] { "--take", "ide" }, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("sync --take ide must not write to the IDE");
            }, ideStamp: "session:changed"));
            Assert.Contains("eObservedMode := IDE;", File.ReadAllText(file));
            Assert.Contains(item.File, ((IEnumerable<object>)result["to_disk"]).Cast<string>());
            Assert.False(result.ContainsKey("partial"));
        }

        [Fact]
        public void SyncTakeDiskKeepsDiskTextAndPreservesTheIdeSide()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var diskText = File.ReadAllText(file);
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;")
                .Replace("F_Scale := x * k;", "F_Scale := x * k; // IDE only");
            var scale = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "F_Scale");
            IDictionary<string, object> current = null;
            var result = ImportCommand.Execute(SyncCall(new[] { "--take", "disk" }, (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { current } } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            Assert.Equal(diskText, File.ReadAllText(file));
            Assert.DoesNotContain("eObservedMode := IDE;", Convert.ToString(current["implementation"]));
            var relative = ExportCommand.Relative(_root, view);
            var preserved = GitRun.In(_root, "show " + ProcessArgs.Quote("refs/cts/overwritten:" + relative + "/" + item.File));
            Assert.Equal(0, preserved.ExitCode);
            Assert.Contains("eObservedMode := IDE;", preserved.Output);
            Assert.False(Equals(result.ContainsKey("partial") ? result["partial"] : false, true));
            // --take decides only the conflict: an edit only the IDE made still reaches its file.
            Assert.Contains("F_Scale := x * k; // IDE only", File.ReadAllText(Path.Combine(view, scale.File.Replace('/', Path.DirectorySeparatorChar))));
            Assert.Equal(new[] { scale.File }, ((IEnumerable<object>)result["to_disk"]).Cast<string>());
            Assert.Single((System.Collections.IEnumerable)result["overwritten_ide_changes"]);
        }

        // What is saved on the right of the side-by-side view: an edited
        // text, the carried side as it opened (saved as it was), or nothing.
        [Theory]
        [InlineData("import", "edited", "eObservedMode := Resolved;")]
        [InlineData("import", "as-is", "eObservedMode := Disk;")]
        [InlineData("import", "unsaved", null)]
        [InlineData("export", "edited", "eObservedMode := Resolved;")]
        [InlineData("export", "as-is", "eObservedMode := IDE;")]
        [InlineData("export", "unsaved", null)]
        public void ToolTakesWhatIsSavedOnTheRight(string command, string save, string expected)
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var snapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml"));
            var changedSnapshot = snapshot.Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            Git("config merge.tool winmerge");
            Git("config mergetool.winmerge.path fake-winmerge");
            IDictionary<string, object> current = null;
            IList<string> shown = null;
            var originalRunner = ConflictTool.StartAndWait;
            try
            {
                ConflictTool.StartAndWait = arguments =>
                {
                    shown = arguments;
                    var right = arguments.Last();
                    if (save == "edited") File.WriteAllText(right, File.ReadAllText(right).Replace("eObservedMode := " + (command == "import" ? "Disk" : "IDE") + ";", "eObservedMode := Resolved;"));
                    if (save == "as-is") File.WriteAllText(right, File.ReadAllText(right));
                };
                var call = Call(command, new[] { "--tool" }, (method, args) =>
                {
                    if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object> { { "objects", 1 } }; }
                    if (method == "project.tree") return Tree(item.Path);
                    if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                    if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new[] { current } } };
                    throw new InvalidOperationException("unexpected agent call " + method);
                }, false, null, "session:changed");
                var result = command == "import" ? ImportCommand.Execute(call) : ExportCommand.Execute(call);
                Assert.True(shown != null, Json.Serialize(result));
                Assert.Equal(command == "import" ? "IDE (its edit)" : "Disk (its edit)", shown[shown.IndexOf("/dl") + 1]);
                if (expected == null)
                {
                    Assert.Null(current);
                    Assert.Contains("eObservedMode := Disk;", File.ReadAllText(file));
                    if (command == "import") Assert.True(result.ContainsKey("partial"));
                    else Assert.Contains(item.File, (IEnumerable<string>)result["pending_import"]);
                    return;
                }
                Assert.Contains(expected, File.ReadAllText(file));
                Assert.Contains(expected, Convert.ToString(current["implementation"]));
                Assert.Equal(new[] { "MAIN" }, ((IEnumerable<object>)result["merged"]).Cast<string>());
                if (command == "export") Assert.Empty((IEnumerable<string>)result["pending_import"]);
                else Assert.False(result.ContainsKey("partial"));
            }
            finally { ConflictTool.StartAndWait = originalRunner; }
        }

        // An export that kept a file the IDE changed too leaves the conflict
        // to the next import: it does not record the IDE as the base.
        [Fact]
        public void AnImportAfterAnExportThatKeptAFileStillSeesTheIdeEdit()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(file, File.ReadAllText(file).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := Disk;"));
            var changedSnapshot = File.ReadAllText(Path.Combine(Fixture, "snapshot.xml")).Replace("eObservedMode := GVL_Bench.eMode;", "eObservedMode := IDE;");
            Func<string, IDictionary<string, object>, IDictionary<string, object>> fake = (method, args) =>
            {
                if (method == "project.export") { File.WriteAllText(Convert.ToString(args["path"]), changedSnapshot); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            };
            ExportCommand.Execute(Call("export", null, fake, false, null, "session:changed"));
            var plan = ImportCommand.Execute(Call("import", new[] { "--dry-run" }, fake, false, null, "session:changed"));
            var conflicts = ((System.Collections.IEnumerable)plan["conflicts"]).Cast<IDictionary<string, object>>();
            Assert.Equal("MAIN", Assert.Single(conflicts)["name"]);
        }

        [Fact]
        public void RenameOfAnObjectInItsOwnFilePrecedesItsTextWrite()
        {
            var view = ViewFolder.Of(_root);
            var before = StViewReader.Read(view);
            var itemBefore = before.Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, itemBefore.File.Replace('/', Path.DirectorySeparatorChar));
            var oldName = itemBefore.Path.Last();
            var newName = oldName + "_Renamed";
            var text = File.ReadAllText(file);
            var pattern = @"(?im)^PROGRAM\s+" + Regex.Escape(oldName) + @"\b";
            Assert.True(Regex.IsMatch(text, pattern), file);
            File.WriteAllText(file, Regex.Replace(text, pattern, "PROGRAM " + newName));
            var renamedFile = Path.Combine(Path.GetDirectoryName(file), Path.GetFileNameWithoutExtension(file).Replace(oldName, newName) + Path.GetExtension(file));
            File.Move(file, renamedFile);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == newName);
            var calls = new List<string>();
            IDictionary<string, object> current = new Dictionary<string, object>
            {
                { "declaration", Strip(item.Declaration) }, { "implementation", item.Implementation },
            };
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(item.Path.Take(item.Path.Length - 1).Concat(new[] { oldName }).ToArray());
                if (method == "objects.rename") return new Dictionary<string, object>();
                if (method == "objects.settext")
                {
                    foreach (var part in new[] { "declaration", "implementation" }) if (args.ContainsKey(part)) current[part] = args[part];
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", new[] { new Dictionary<string, object>(current) { { "guid", "11111111-1111-1111-1111-111111111111" } } } },
                };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Contains("objects.rename", calls);
            Assert.True(calls.IndexOf("objects.rename") < calls.IndexOf("objects.settext"));
            Assert.Equal(new[] { item.Key }, ((IEnumerable<object>)result["renamed_objects"]).Cast<string>());
        }

        // A renamed function block whose references and body changed too is
        // one rename: its members keep their guids, one it lost is deleted,
        // a new one is made below it.
        [Fact]
        public void A_renamed_function_block_with_edits_keeps_its_guid_and_its_members()
        {
            var view = ViewFolder.Of(_root);
            var tree = ViewTree(view);
            string GuidOf(params string[] names)
            {
                var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "FB_Valve");
                IDictionary<string, object> node = tree;
                foreach (var name in item.Path.Concat(names.Skip(1)))
                    node = ((IEnumerable<object>)node["children"]).Cast<IDictionary<string, object>>().Single(child => string.Equals(Convert.ToString(child["name"]), name, StringComparison.OrdinalIgnoreCase));
                return Convert.ToString(node["guid"]);
            }
            var fb = GuidOf("FB_Valve");
            var action = GuidOf("FB_Valve", "A_Reset");
            var method = GuidOf("FB_Valve", "M_Toggle");
            var file = Directory.GetFiles(view, "FB_Valve.st", SearchOption.AllDirectories).Single();
            File.Delete(file);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), "FB_Gate.st"), "FUNCTION_BLOCK FB_Gate\nVAR\n\txOpen : BOOL;\n\txBusy : BOOL;\nEND_VAR\nEND_FUNCTION_BLOCK\n\n"
                + "PROPERTY P_Open : BOOL\nGET\n// --- implementation ---\nP_Open := xOpen;\nEND_GET\nSET\n// --- implementation ---\nxOpen := P_Open;\nEND_SET\nEND_PROPERTY\n\n"
                + "METHOD M_Toggle : BOOL\n// --- implementation ---\nxBusy := FALSE;\nxOpen := NOT xOpen;\nM_Toggle := xOpen;\nEND_METHOD\n\n"
                + "METHOD M_Close : BOOL\n// --- implementation ---\nxOpen := FALSE;\nEND_METHOD\n");
            var gvl = Directory.GetFiles(view, "GVL_Fixture.st", SearchOption.AllDirectories).Single();
            File.WriteAllText(gvl, File.ReadAllText(gvl).Replace("FB_Valve", "FB_Gate"));
            var calls = new List<string>();
            var deleted = new List<string>();
            var current = new Dictionary<string, IDictionary<string, object>>();
            IDictionary<string, object> created = null;
            IDictionary<string, object> Fake(string name, IDictionary<string, object> args)
            {
                calls.Add(name);
                if (name == "project.tree") return tree;
                if (name == "objects.rename")
                {
                    Assert.Equal(fb, args["guid"]);
                    Assert.Equal("FB_Gate", args["name"]);
                    return new Dictionary<string, object>();
                }
                if (name == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                if (name == "objects.create") { created = new Dictionary<string, object>(args); return new Dictionary<string, object> { { "guid", "created-1" } }; }
                if (name == "objects.settext") { current[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (name == "objects.texts") return new Dictionary<string, object> { { "objects", current.Select(pair => { var row = new Dictionary<string, object>(pair.Value); row["guid"] = pair.Key; return (IDictionary<string, object>)row; }).ToList() } };
                if (name == "project.export") return SnapshotReply(args);
                throw new InvalidOperationException("unexpected agent call " + name);
            }
            var plan = ImportCommand.Build(ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, Fake)));
            Assert.False(plan.Details.Any(detail => detail.StartsWith("would be refused", StringComparison.Ordinal)), string.Join("\n", plan.Details));
            Assert.Contains(new KeyValuePair<string, object>("renamed", 1), plan.Pairs);
            Assert.Contains(new KeyValuePair<string, object>("added", 1), plan.Pairs);
            Assert.Contains(new KeyValuePair<string, object>("deleted", 1), plan.Pairs);
            Assert.Equal(new[] { "project.tree" }, calls.Distinct());
            var result = ImportCommand.Execute(ImportCall(null, Fake));
            Assert.Contains("objects.rename", calls);
            Assert.Equal(new[] { action }, deleted);
            Assert.Equal("method", created["kind"]);
            Assert.Equal("M_Close", created["name"]);
            Assert.Equal(fb, created["parent_guid"]);
            Assert.Contains("xBusy := FALSE;", Convert.ToString(current[method]["implementation"]));
            Assert.Contains("xBusy : BOOL;", Convert.ToString(current[fb]["declaration"]));
            Assert.True(calls.IndexOf("objects.rename") < calls.IndexOf("objects.settext"));
            Assert.Equal(new[] { "FB_Gate" }, ((IEnumerable<object>)result["renamed_objects"]).Cast<string>().Select(key => key.Split('/').Last()));
        }

        // VAR_GLOBAL alone reads as a GVL: a new file whose pragma names
        // persistent or task-local variables is created as that type.
        [Theory]
        [InlineData("261bd6e6-249c-4232-bb6f-84c2fbeef430", "persistent_gvl")]
        [InlineData("3183921b-cc91-4712-9781-c3b6555122b5", "persistent_gvl")]
        [InlineData("c2cda7a9-0ba4-4146-b563-22a42fa0eb72", "task_local_gvl")]
        public void A_new_file_with_a_type_pragma_is_created_as_that_type(string type, string kind)
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(found => found.Path.Last() == "GVL_Motors");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), "GVL_Keep.st"),
                "(* cds-text-sync: TypeGuid=\"{" + type + "}\" *)\nVAR_GLOBAL PERSISTENT RETAIN\n\tnKept : UDINT;\nEND_VAR\n");
            IDictionary<string, object> created = null;
            var texts = new Dictionary<string, Dictionary<string, object>>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(item.Path.Take(item.Path.Length - 1).ToArray());
                if (method == "objects.create") { created = new Dictionary<string, object>(args); return new Dictionary<string, object> { { "guid", "guid-new" } }; }
                if (method == "objects.settext") { texts[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", texts.Values.ToArray() } };
                return new Dictionary<string, object>();
            }));
            Assert.Equal(kind, created["kind"]);
            Assert.Equal(type, created["type_guid"]);
            Assert.Equal("GVL_Keep", created["name"]);
        }

        // Two lists of globals alike only in their keywords are a delete and an add.
        [Fact]
        public void A_deleted_and_an_added_list_alike_only_in_keywords_are_no_rename()
        {
            var view = ViewFolder.Of(_root);
            var tree = ViewTree(view);
            var file = Directory.GetFiles(view, "GVL_Motors.st", SearchOption.AllDirectories).Single();
            File.Delete(file);
            File.WriteAllText(Path.Combine(Path.GetDirectoryName(file), "GVL_Pumps.st"), "{attribute 'qualified_only'}\nVAR_GLOBAL\n\txP1Start : BOOL;\n\tnP1Starts : UDINT;\nEND_VAR\n");
            var plan = ImportCommand.Build(ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? tree : throw new InvalidOperationException("dry run must not write: " + method))));
            Assert.DoesNotContain(plan.Pairs, pair => pair.Key == "renamed");
            Assert.Contains(new KeyValuePair<string, object>("added", 1), plan.Pairs);
            Assert.Contains(new KeyValuePair<string, object>("deleted", 1), plan.Pairs);
        }

        // The IDE compiles a moved object where it was: one moved out of its
        // application into the project's POUs is deleted and made there.
        [Fact]
        public void A_file_moved_out_of_its_application_is_a_delete_and_an_add()
        {
            var view = ViewFolder.Of(_root);
            var tree = ViewTree(view);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            IDictionary<string, object> node = tree;
            foreach (var name in item.Path.Take(item.Path.Length - 1))
                node = ((IList<IDictionary<string, object>>)node["children"]).Single(child => Equals(child["name"], name));
            node["type"] = "639b491f-5557-464c-af91-1471bac9f549";
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            File.Move(file, Path.Combine(view, Path.GetFileName(file)));
            var plan = ImportCommand.Build(ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? tree : throw new InvalidOperationException("dry run must not write: " + method))));
            Assert.DoesNotContain(plan.Pairs, pair => pair.Key == "renamed");
            Assert.Contains(new KeyValuePair<string, object>("added", 1), plan.Pairs);
            Assert.Contains(new KeyValuePair<string, object>("deleted", 1), plan.Pairs);
            node.Remove("type");
            plan = ImportCommand.Build(ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
                method == "project.tree" ? tree : throw new InvalidOperationException("dry run must not write: " + method))));
            Assert.Contains(new KeyValuePair<string, object>("renamed", 1), plan.Pairs);
        }

        [Fact]
        public void A_file_moved_into_a_new_folder_moves_its_object_there_without_a_delete()
        {
            var view = ViewFolder.Of(_root);
            var item = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == "MAIN");
            var file = Path.Combine(view, item.File.Replace('/', Path.DirectorySeparatorChar));
            var folder = Path.Combine(Path.GetDirectoryName(file), "Moved");
            Directory.CreateDirectory(folder);
            File.Move(file, Path.Combine(folder, Path.GetFileName(file)));
            var moved = StViewReader.Read(view).Objects.First(candidate => candidate.Path.Last() == item.Path.Last());
            var calls = new List<string>();
            IDictionary<string, object> current = new Dictionary<string, object>
            {
                { "declaration", Strip(item.Declaration) }, { "implementation", item.Implementation },
            };
            IDictionary<string, object> Fake(string method, IDictionary<string, object> args)
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.create")
                {
                    Assert.Equal("folder", args["kind"]);
                    return new Dictionary<string, object> { { "guid", "22222222-2222-2222-2222-222222222222" } };
                }
                if (method == "objects.move")
                {
                    Assert.Equal("11111111-1111-1111-1111-111111111111", args["guid"]);
                    Assert.Equal("22222222-2222-2222-2222-222222222222", args["parent_guid"]);
                    return new Dictionary<string, object>();
                }
                if (method == "objects.settext")
                {
                    foreach (var part in new[] { "declaration", "implementation" }) if (args.ContainsKey(part)) current[part] = args[part];
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", new[] { new Dictionary<string, object>(current) { { "guid", "11111111-1111-1111-1111-111111111111" } } } },
                };
                if (method == "project.export") return SnapshotReply(args);
                throw new InvalidOperationException("unexpected agent call " + method);
            }
            var plan = ImportCommand.Build(ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, Fake, deny: new[] { "delete_pou" })));
            Assert.Equal(new[] { "renamed " + item.File + " -> " + moved.File + ": the object keeps its GUID",
                "would create Moved " + moved.File.Substring(0, moved.File.LastIndexOf('/')) }, plan.Details);
            Assert.Contains(new KeyValuePair<string, object>("added", 0), plan.Pairs);
            Assert.Contains(new KeyValuePair<string, object>("renamed", 1), plan.Pairs);
            Assert.DoesNotContain("objects.move", calls);
            var result = ImportCommand.Execute(ImportCall(null, Fake, deny: new[] { "delete_pou" }));
            Assert.Contains("renamed " + moved.Key, ImportCommand.Build(result).Details);
            Assert.DoesNotContain("objects.delete", calls);
            Assert.DoesNotContain("objects.rename", calls);
            Assert.True(calls.IndexOf("objects.create") < calls.IndexOf("objects.move"), string.Join(",", calls));
            Assert.Equal(new[] { moved.Key }, ((IEnumerable<object>)result["renamed_objects"]).Cast<string>());
        }

        // A renamed folder brings its old file along: the old folder's guid
        // and name, rewritten as the folder the import made.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void CreatesAnUnmarkedNewFolderBeforeItsOneMemberPerFileGVL(bool renamedFolderFile)
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var parent = Path.GetDirectoryName(appContainer);
            var newFolder = Path.Combine(parent, "NewFolder");
            Directory.CreateDirectory(newFolder);
            if (renamedFolderFile) File.WriteAllText(Path.Combine(newFolder, ".cds-object.xml"), File.ReadAllText(appContainer)
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">OldFolder</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType));
            File.WriteAllText(Path.Combine(newFolder, "GVL_New.st"), "VAR_GLOBAL\n    xNew : BOOL;\nEND_VAR\n");
            var parentKey = Path.GetRelativePath(view, parent).Replace('\\', '/');
            var folderEntry = File.ReadAllText(appContainer)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", "33333333-3333-3333-3333-333333333333")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">NewFolder</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType);
            var calls = new List<string>();
            var currentGuid = 0;
            var current = new Dictionary<string, IDictionary<string, object>>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method + ":" + (args.ContainsKey("kind") ? args["kind"] : ""));
                if (method == "project.tree") return Tree(parentKey.Split('/'));
                if (method == "objects.create")
                {
                    if (Equals(args["kind"], "folder"))
                    {
                        // The folder's file names its guid: the IDE keeps it while no object has it.
                        Assert.Equal(renamedFolderFile ? "32d92914-bcb4-4227-b529-32fd90910eca" : null, args.TryGetValue("guid", out var own) ? own : null);
                        return new Dictionary<string, object> { { "guid", "33333333-3333-3333-3333-333333333333" } };
                    }
                    currentGuid++;
                    return new Dictionary<string, object> { { "guid", currentGuid.ToString() } };
                }
                if (method == "objects.settext")
                {
                    current[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args);
                    return new Dictionary<string, object>();
                }
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", current.Select(pair => { var item = new Dictionary<string, object>(pair.Value); item["guid"] = pair.Key; return (IDictionary<string, object>)item; }).ToList() },
                };
                if (method == "project.export")
                {
                    Assert.Equal(new[] { "33333333-3333-3333-3333-333333333333" }, ((IEnumerable<string>)args["guids"]).ToArray());
                    return SnapshotReply(args, folderEntry);
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var createFolder = calls.IndexOf("objects.create:folder");
            var createGvl = calls.IndexOf("objects.create:gvl");
            Assert.True(createFolder >= 0 && createGvl > createFolder, string.Join(",", calls));
            Assert.Equal(new[] { "NewFolder" }, (IList<string>)result["created_native_objects"]);
            // The new folder's file is on disk as export writes it: the next export adds nothing.
            var folderFile = Path.Combine(newFolder, ".cds-object.xml");
            Assert.Equal(Encoding.UTF8.GetString(ViewExport.NativeBytes(XElement.Parse(folderEntry, LoadOptions.PreserveWhitespace), false)), File.ReadAllText(folderFile));
            Assert.Contains(parentKey + "/NewFolder/.cds-object.xml", (IList<string>)result["to_disk"]);
        }

        // An empty folder's file is Name.xml, not Name/.cds-object.xml: a new one
        // is made as a folder, with the guid its file names, and its file stays
        // where it is (a folder below a visualization, after a branch switch, #74).
        [Fact]
        public void CreatesANewEmptyFolderFromItsXmlFileWithItsGuid()
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var parent = Path.GetDirectoryName(appContainer);
            var parentKey = Path.GetRelativePath(view, parent).Replace('\\', '/');
            var entry = File.ReadAllText(appContainer)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", "44444444-4444-4444-4444-444444444444")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">Empty</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType);
            var file = Path.Combine(parent, "Empty.xml");
            File.WriteAllText(file, entry);
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return Tree(parentKey.Split('/'));
                if (method == "objects.create")
                {
                    Assert.Equal("folder", args["kind"]);
                    Assert.Equal("Empty", args["name"]);
                    Assert.Equal("11111111-1111-1111-1111-111111111111", args["parent_guid"]);
                    Assert.Equal("44444444-4444-4444-4444-444444444444", args["guid"]);
                    return new Dictionary<string, object> { { "guid", "44444444-4444-4444-4444-444444444444" } };
                }
                if (method == "project.export") return SnapshotReply(args, entry);
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(1, calls.Count(call => call == "objects.create"));
            Assert.Equal(new[] { "Empty" }, (IList<string>)result["created_native_objects"]);
            Assert.False(Directory.Exists(Path.Combine(parent, "Empty")));
            Assert.Equal(Encoding.UTF8.GetString(ViewExport.NativeBytes(XElement.Parse(entry, LoadOptions.PreserveWhitespace), false)), File.ReadAllText(file));
        }

        [Fact]
        public void CreatesAFileAtTheViewTopAtTheProjectRoot()
        {
            var view = ViewFolder.Of(_root);
            File.WriteAllText(Path.Combine(view, "F_Shared.st"), "FUNCTION F_Shared : INT\nVAR_INPUT\n\tx : INT;\nEND_VAR\n// --- implementation ---\nF_Shared := x;\nEND_FUNCTION\n");
            var anyPath = StViewReader.Read(view).Objects.First(item => item.Path.Last() == "FB_Valve").Path;
            var creates = new List<IDictionary<string, object>>();
            var current = new Dictionary<string, IDictionary<string, object>>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(anyPath);
                if (method == "objects.create")
                {
                    creates.Add(new Dictionary<string, object>(args));
                    current["root-guid"] = new Dictionary<string, object>(args);
                    return new Dictionary<string, object> { { "guid", "root-guid" } };
                }
                if (method == "objects.settext") return new Dictionary<string, object>();
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", current.Select(pair => { var item = new Dictionary<string, object>(pair.Value); item["guid"] = pair.Key; return (IDictionary<string, object>)item; }).ToList() },
                };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var create = creates.Single();
            Assert.Equal("F_Shared", create["name"]);
            Assert.Equal(true, create["root"]);
            Assert.False(create.ContainsKey("parent_guid"));
        }

        [Fact]
        public void CreatesANewInterfaceAndItsMethodWithoutAFolderOfTheSameName()
        {
            var view = ViewFolder.Of(_root);
            var neighbour = Directory.GetFiles(view, "FB_Valve.st", SearchOption.AllDirectories).Single();
            var folder = Path.GetDirectoryName(neighbour);
            File.WriteAllText(Path.Combine(folder, "I_New.st"), "INTERFACE I_New\nEND_INTERFACE\n");
            File.WriteAllText(Path.Combine(folder, "I_New.M_New.st"), "METHOD M_New : BOOL\nVAR_INPUT\n\tx : BOOL;\nEND_VAR\n");
            var parentPath = StViewReader.Read(view).Objects.First(item => item.Path.Last() == "FB_Valve").Path;
            var creates = new List<string>();
            var current = new Dictionary<string, IDictionary<string, object>>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(parentPath);
                if (method == "objects.create")
                {
                    creates.Add(args["kind"] + ":" + args["name"]);
                    var guid = "created-" + creates.Count;
                    current[guid] = new Dictionary<string, object>(args);
                    return new Dictionary<string, object> { { "guid", guid } };
                }
                if (method == "objects.settext") return new Dictionary<string, object>();
                if (method == "objects.texts") return new Dictionary<string, object>
                {
                    { "objects", current.Select(pair => { var item = new Dictionary<string, object>(pair.Value); item["guid"] = pair.Key; return (IDictionary<string, object>)item; }).ToList() },
                };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(new[] { "interface:I_New", "method:M_New" }, creates);
        }

        [Fact]
        public void CreatesPropertyAccessorsInsideThePropertyCreate()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "FB_Valve.st", SearchOption.AllDirectories).Single();
            File.AppendAllText(file, "\nACTION A_LiveTmp:\nxOpen := FALSE;\nEND_ACTION\n\nPROPERTY P_LiveTmp : BOOL\nGET\n// --- implementation ---\nP_LiveTmp := xOpen;\nEND_GET\nSET\n// --- implementation ---\nxOpen := P_LiveTmp;\nEND_SET\nEND_PROPERTY\n");
            var current = new Dictionary<string, IDictionary<string, object>>();
            var creates = new List<IDictionary<string, object>>();
            var next = 0;
            var parent = StViewReader.Read(view).Objects.First(item => item.Path.Last() == "FB_Valve");
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree(parent.Path);
                if (method == "objects.create")
                {
                    creates.Add(new Dictionary<string, object>(args));
                    var guid = "created-" + (++next);
                    if (Equals(args["kind"], "property")) return new Dictionary<string, object>
                    {
                        { "guid", guid }, { "accessors", new List<object>
                            { new Dictionary<string, object> { { "name", "Get" }, { "guid", "get-guid" } }, new Dictionary<string, object> { { "name", "Set" }, { "guid", "set-guid" } } } },
                    };
                    return new Dictionary<string, object> { { "guid", guid } };
                }
                if (method == "objects.settext") { current[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", current.Select(pair => { var row = new Dictionary<string, object>(pair.Value); row["guid"] = pair.Key; return (IDictionary<string, object>)row; }).ToList() } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(new[] { "action", "property" }, creates.Select(args => Convert.ToString(args["kind"])));
            var propertyCreate = creates.Single(args => Equals(args["kind"], "property"));
            Assert.Equal(new Dictionary<string, string> { { "Get", "P_LiveTmp := xOpen;" }, { "Set", "xOpen := P_LiveTmp;" } },
                (IDictionary<string, string>)propertyCreate["accessors"]);
            var createdNames = ((IEnumerable<object>)result["created_text_objects"]).Cast<string>().ToList();
            Assert.Contains("Get", createdNames);
            Assert.Contains("Set", createdNames);
            Assert.Equal(4, current.Count);
        }

        // A GET or SET the file adds to a property the IDE has is made below
        // it; the import once listed it as added and left it out.
        [Theory]
        [InlineData("Get")]
        [InlineData("Set")]
        public void ImportCreatesAnAccessorTheFileAddsToAProperty(string accessor)
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "FB_Valve.st");
            var full = File.ReadAllText(file);
            var before = SnapshotWithout(accessor, "86ef565f-8a12-49c4-af5a-19efc90edbeb");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(before, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            File.WriteAllText(file, full);
            var creates = new List<IDictionary<string, object>>();
            var current = new Dictionary<string, IDictionary<string, object>>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree("PLC_Stabur/Plc Logic/Application/FB_Valve/P_Open".Split('/'));
                if (method == "objects.create") { creates.Add(new Dictionary<string, object>(args)); return new Dictionary<string, object> { { "guid", "accessor-guid" } }; }
                if (method == "objects.settext") { current[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", current.Select(pair => { var row = new Dictionary<string, object>(pair.Value); row["guid"] = pair.Key; return (IDictionary<string, object>)row; }).ToList() } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var create = creates.Single();
            Assert.Equal("accessor", create["kind"]);
            Assert.Equal(accessor, create["name"]);
            Assert.Equal("11111111-1111-1111-1111-111111111111", create["parent_guid"]);
            Assert.Contains("accessor-guid", current.Keys);
            Assert.Contains(accessor, ((IEnumerable<object>)result["created_text_objects"]).Cast<string>());
        }

        // An accessor made on its own comes with a VAR block: the file's empty
        // declaration replaces it.
        [Fact]
        public void ImportWritesTheEmptyDeclarationOfAnAddedAccessor()
        {
            var view = ViewFolder.Of(_root);
            var file = Path.Combine(view, "PLC_Stabur", "Plc Logic", "Application", "FB_Valve.st");
            var before = SnapshotWithout("Set", "86ef565f-8a12-49c4-af5a-19efc90edbeb");
            File.Delete(StampPath());
            Export((method, args) => { File.Copy(before, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); });
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_GET\n", "END_GET\nSET\n// --- implementation ---\nxOpen := P_Open;\nEND_SET\n"));
            var writes = new List<IDictionary<string, object>>();
            ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return Tree("PLC_Stabur/Plc Logic/Application/FB_Valve/P_Open".Split('/'));
                if (method == "objects.create") return new Dictionary<string, object> { { "guid", "accessor-guid" } };
                if (method == "objects.settext") { writes.Add(new Dictionary<string, object>(args)); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", writes.Select(row => (object)row).ToList() } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var write = writes.Single(row => Equals(row["guid"], "accessor-guid"));
            Assert.Equal("", write["declaration"]);
            Assert.Equal("xOpen := P_Open;", write["implementation"]);
        }

        // import --force gives back a property the IDE lost: the property is
        // made with its accessors, which are not made a second time, and the
        // answer names each object it made with its file, the accessors too.
        [Fact]
        public void ImportForceRecreatesAPropertyTheIdeDeletedWithItsAccessors()
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            foreach (var guid in new[] { "86ef565f-8a12-49c4-af5a-19efc90edbeb" })
                snapshot.Descendants().Where(element => (string)element.Attribute("Name") == "MetaObject"
                    && element.Elements().Any(child => (string)child.Attribute("Name") == "Guid" && child.Value == guid
                        || (string)child.Attribute("Name") == "ParentGuid" && child.Value == guid))
                    .Select(element => element.Parent).ToList().ForEach(entry => entry.Remove());
            var without = Path.Combine(_root, "without-property.xml");
            snapshot.Save(without);
            var creates = new List<IDictionary<string, object>>();
            var current = new Dictionary<string, IDictionary<string, object>>();
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.export") { File.Copy(without, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree("PLC_Stabur/Plc Logic/Application/FB_Valve".Split('/'));
                if (method == "objects.create")
                {
                    creates.Add(new Dictionary<string, object>(args));
                    return new Dictionary<string, object> { { "guid", "property-guid" }, { "accessors", new List<object>
                        { new Dictionary<string, object> { { "name", "Get" }, { "guid", "get-guid" } }, new Dictionary<string, object> { { "name", "Set" }, { "guid", "set-guid" } } } } };
                }
                if (method == "objects.settext") { current[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", current.Select(pair => { var row = new Dictionary<string, object>(pair.Value); row["guid"] = pair.Key; return (IDictionary<string, object>)row; }).ToList() } };
                if (method == "objects.export") return new Dictionary<string, object> { { "objects", new List<object>() } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }, ideStamp: "session:changed"));
            var create = creates.Single();
            Assert.Equal("property", create["kind"]);
            Assert.Equal(new[] { "Get", "Set" }, ((IDictionary<string, string>)create["accessors"]).Keys.OrderBy(key => key));
            Assert.Equal(new[] { "get-guid", "property-guid", "set-guid" }, current.Keys.OrderBy(key => key));
            var made = ((IEnumerable<object>)result["created_objects"]).Cast<IDictionary<string, object>>().ToList();
            Assert.Equal(new[] { "Get", "P_Open", "Set" }, made.Select(item => Convert.ToString(item["name"])).OrderBy(name => name, StringComparer.Ordinal));
            Assert.All(made, item => Assert.Equal("PLC_Stabur/Plc Logic/Application/FB_Valve.st", item.TryGetValue("path", out var path) ? path : null));
        }

        // The dry run of import --force names a property the IDE deleted, with
        // its accessors, as made again and their IDE changes as overwritten, as
        // the import's answer then does, JSON and text alike; it lists none of
        // them as only the IDE changed, which cts sync would settle, and tells
        // no one to run the cts import --force it is.
        [Fact]
        public void ADryRunOfForceNamesThePropertyTheIdeDeletedAsMadeAgainAsTheImportDoes()
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            snapshot.Descendants().Where(element => (string)element.Attribute("Name") == "MetaObject"
                    && element.Elements().Any(child => ((string)child.Attribute("Name") == "Guid" || (string)child.Attribute("Name") == "ParentGuid")
                        && child.Value == "86ef565f-8a12-49c4-af5a-19efc90edbeb"))
                .Select(element => element.Parent).ToList().ForEach(entry => entry.Remove());
            var without = Path.Combine(_root, "without-property.xml");
            snapshot.Save(without);
            var current = new Dictionary<string, IDictionary<string, object>>();
            IDictionary<string, object> Fake(string method, IDictionary<string, object> args)
            {
                if (method == "project.export") { File.Copy(without, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree("PLC_Stabur/Plc Logic/Application/FB_Valve".Split('/'));
                if (method == "objects.create")
                    return new Dictionary<string, object> { { "guid", "property-guid" }, { "accessors", new List<object>
                        { new Dictionary<string, object> { { "name", "Get" }, { "guid", "get-guid" } }, new Dictionary<string, object> { { "name", "Set" }, { "guid", "set-guid" } } } } };
                if (method == "objects.settext") { current[Convert.ToString(args["guid"])] = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", current.Select(pair => { var row = new Dictionary<string, object>(pair.Value); row["guid"] = pair.Key; return (IDictionary<string, object>)row; }).ToList() } };
                if (method == "objects.export") return new Dictionary<string, object> { { "objects", new List<object>() } };
                throw new InvalidOperationException("unexpected agent call " + method);
            }
            var dry = ImportCommand.Execute(ImportCall(new[] { "--force", "--dry-run" }, Fake, ideStamp: "session:changed"));
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.Empty(current);
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, Fake, ideStamp: "session:changed"));
            foreach (var key in new[] { "created_objects", "deleted_objects", "overwritten_ide_changes" })
                Assert.Equal(Listed(result, key), Listed(dry, key));
            var file = "PLC_Stabur/Plc Logic/Application/FB_Valve.st";
            Assert.Equal(new[] { "Get " + file, "P_Open " + file, "Set " + file }, Listed(dry, "created_objects"));
            Assert.Empty((System.Collections.IEnumerable)((IDictionary<string, object>)dry["objects"])["ide_changed"]);
            Assert.False(((IDictionary<string, object>)dry["summary"]).ContainsKey("ide_changed"), Json.Pretty(dry));
            var lines = ImportCommand.Build(dry).Details;
            Assert.Contains("would create P_Open " + file, lines);
            Assert.Contains("would overwrite the IDE's change of PLC_Stabur/Plc Logic/Application/FB_Valve/P_Open", lines);
            Assert.DoesNotContain(lines, line => line.StartsWith("ide_changed ", StringComparison.Ordinal) || line.Contains("cts sync", StringComparison.Ordinal)
                || line.Contains("cts import --force", StringComparison.Ordinal));
        }

        // The names an import's answer gives under *key*, each made object's with its file, in order.
        static List<string> Listed(IDictionary<string, object> answer, string key) => answer.TryGetValue(key, out var list)
            ? ((System.Collections.IEnumerable)list).Cast<object>().Select(item => item is IDictionary<string, object> made ? made["name"] + " " + made["path"] : Convert.ToString(item))
                .OrderBy(name => name, StringComparer.Ordinal).ToList()
            : new List<string>();

        string SnapshotWithout(string name, string parentGuid)
        {
            var snapshot = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            snapshot.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == name)
                && element.Elements().Any(child => (string)child.Attribute("Name") == "ParentGuid" && child.Value == parentGuid))
                .Parent.Remove();
            var path = Path.Combine(_root, "without-" + name + ".xml");
            snapshot.Save(path);
            return path;
        }

        [Fact]
        public void ImportWithoutBaseWritesDiskEditsAndDoesNotDeleteMissingFiles()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            var item = StViewReader.Read(view).Objects.First(candidate => Path.Combine(view, candidate.File.Replace('/', Path.DirectorySeparatorChar)) == file);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// no base edit\nEND_PROGRAM"));
            var missing = Directory.GetFiles(view, "GVL_Bench.st", SearchOption.AllDirectories).Single();
            File.Delete(missing);
            GitRepository.Run(_root, "update-ref -d refs/cts/base");
            var current = new Dictionary<string, object>();
            var deleted = false;
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"])); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") { var read = new Dictionary<string, object>(current); return new Dictionary<string, object> { { "objects", new[] { read } } }; }
                if (method == "objects.delete") { deleted = true; return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.False(deleted);
            Assert.Single((IList<string>)result["updated_text_objects"]);
            Assert.Contains("// no base edit", Convert.ToString(current["implementation"]));
            Assert.NotNull(result["base"]);
            var answer = ImportCommand.Build(result);
            Assert.Contains(answer.Pairs, pair => pair.Key == "native" && Equals(pair.Value, 0));
            Assert.DoesNotContain(answer.Details, detail => detail.StartsWith("deleted ", StringComparison.Ordinal));
            var plan = ComparePlanner.Plan(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"])); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var objects = (IDictionary<string, object>)plan["objects"];
            var ideChanged = ((System.Collections.IEnumerable)objects["ide_changed"]).Cast<IDictionary<string, object>>();
            Assert.Contains(ideChanged, record => Equals(record["path"], Path.GetRelativePath(view, missing).Replace('\\', '/'))
                && Equals(record["reason"], "not in the view; cts sync writes it to disk"));
        }

        [Fact]
        public void ImportFromAnotherProjectFilesSyncWritesTheDiskTextAndTakesTheFolderOver()
        {
            var view = ViewFolder.Of(_root);
            var file = MainFile(view);
            var item = StViewReader.Read(view).Objects.First(candidate => Path.Combine(view, candidate.File.Replace('/', Path.DirectorySeparatorChar)) == file);
            File.WriteAllText(file, File.ReadAllText(file).Replace("END_PROGRAM", "// the branch's edit\nEND_PROGRAM"));
            SyncBase.SaveProject(_root, Path.Combine(Path.GetDirectoryName(_project), "older copy.project"));
            var current = new Dictionary<string, object>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.export") { File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"])); return new Dictionary<string, object>(); }
                if (method == "project.tree") return Tree(item.Path);
                if (method == "objects.settext") { current = new Dictionary<string, object>(args); return new Dictionary<string, object>(); }
                if (method == "objects.texts") { var read = new Dictionary<string, object>(current); return new Dictionary<string, object> { { "objects", new[] { read } } }; }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Single((IList<string>)result["updated_text_objects"]);
            Assert.Contains("// the branch's edit", Convert.ToString(current["implementation"]));
            Assert.Null(SyncBase.OtherProject(_root, _project));
            Git("add -A");
            Assert.Equal("", GitRepository.Run(_root, "diff --cached --name-only refs/cts/base -- project-view").Trim());
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ExportOfAnotherProjectFileWritesWhatABranchSwitchChangedAndKeepsUncommittedEdits(bool anotherProject)
        {
            var view = ViewFolder.Of(_root);
            var files = Directory.GetFiles(view, "*.st", SearchOption.AllDirectories).OrderBy(path => path, StringComparer.Ordinal).ToList();
            var switched = files[0];
            var edited = files[1];
            var exported = File.ReadAllText(switched);
            Git("add -A");
            Git("commit -qm export");
            File.WriteAllText(switched, exported + "// on the other branch\n");
            Git("commit -qam switch");
            File.WriteAllText(edited, File.ReadAllText(edited) + "// not committed\n");
            if (anotherProject) SyncBase.SaveProject(_root, Path.Combine(Path.GetDirectoryName(_project), "older copy.project"));
            Export((method, args) =>
            {
                File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]));
                return new Dictionary<string, object>();
            });
            Assert.Equal(anotherProject ? exported : exported + "// on the other branch\n", File.ReadAllText(switched));
            Assert.EndsWith("// not committed\n", File.ReadAllText(edited), StringComparison.Ordinal);
        }

        static string Strip(string text)
        {
            var lines = (text ?? "").Replace("\r\n", "\n").Split('\n').ToList();
            if (lines.Count > 0 && lines[0].TrimStart().StartsWith("(* cds-text-sync:", StringComparison.OrdinalIgnoreCase)) lines.RemoveAt(0);
            return string.Join("\n", lines).Trim();
        }

        [Fact]
        public void DeletesTheFolderEmptiedByItsLastObjectDeletion()
        {
            var treePath = EmptiedFolder(out var newFolder);
            var deleted = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TreeWithGuids(treePath);
                if (method == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(new[] { "guid-" + treePath.Length, "guid-" + (treePath.Length - 1) }, deleted);
            Assert.Contains("EmptyAfterImport", ((IEnumerable<object>)result["deleted_objects"]).Cast<string>());
            Assert.False(Directory.Exists(newFolder));
        }

        // A folder's file is Name.xml while it is empty and Name/.cds-object.xml while objects lie
        // below it: a branch whose folder is empty deletes the objects below it and leaves the
        // folder, whose two files go to the base as the disk has them.
        [Fact]
        public void A_folder_the_disk_empties_stays_in_the_IDE_with_its_file_now_Name_xml()
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var parent = Path.GetDirectoryName(appContainer);
            var folderXml = File.ReadAllText(appContainer)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", "44444444-4444-4444-4444-444444444444")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">Visus</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType);
            var newFolder = Path.Combine(parent, "Visus");
            Directory.CreateDirectory(newFolder);
            File.WriteAllText(Path.Combine(newFolder, ".cds-object.xml"), folderXml);
            var screen = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(Path.Combine(newFolder, "Visu_One.xml"), File.ReadAllText(screen)
                .Replace("<Single Name=\"Name\" Type=\"string\">Visualization</Single>", "<Single Name=\"Name\" Type=\"string\">Visu_One</Single>"));
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            SyncBase.SaveStamp(StampPath(), _project, _stamp, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            Directory.Delete(newFolder, true);
            File.WriteAllText(Path.Combine(parent, "Visus.xml"), folderXml);
            var treePath = Path.GetRelativePath(view, parent).Replace('\\', '/').Split('/').Concat(new[] { "Visus", "Visu_One" }).ToArray();
            var deleted = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TreeWithGuids(treePath);
                if (method == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(new[] { "guid-" + treePath.Length }.SequenceEqual(deleted), Json.Pretty(result));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
            var baseFiles = GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base").Split('\n');
            Assert.Contains(baseFiles, path => path.EndsWith("/Visus.xml", StringComparison.Ordinal));
            Assert.DoesNotContain(baseFiles, path => path.Contains("/Visus/"));
        }

        // The other way: a branch fills the empty folder; the folder stays, its objects are made.
        [Fact]
        public void A_folder_the_disk_fills_stays_in_the_IDE_and_gets_its_objects()
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var parent = Path.GetDirectoryName(appContainer);
            var folderXml = File.ReadAllText(appContainer)
                .Replace("32d92914-bcb4-4227-b529-32fd90910eca", "44444444-4444-4444-4444-444444444444")
                .Replace("<Single Name=\"Name\" Type=\"string\">Application</Single>", "<Single Name=\"Name\" Type=\"string\">Visus</Single>")
                .Replace("639b491f-5557-464c-af91-1471bac9f549", ObjectKinds.FolderType);
            File.WriteAllText(Path.Combine(parent, "Visus.xml"), folderXml);
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            SyncBase.SaveStamp(StampPath(), _project, _stamp, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            File.Delete(Path.Combine(parent, "Visus.xml"));
            var newFolder = Path.Combine(parent, "Visus");
            Directory.CreateDirectory(newFolder);
            File.WriteAllText(Path.Combine(newFolder, ".cds-object.xml"), folderXml);
            var screen = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            var file = Path.Combine(newFolder, "Visu_One.xml");
            File.WriteAllText(file, File.ReadAllText(screen)
                .Replace("<Single Name=\"Name\" Type=\"string\">Visualization</Single>", "<Single Name=\"Name\" Type=\"string\">Visu_One</Single>"));
            var treePath = Path.GetRelativePath(view, parent).Replace('\\', '/').Split('/').Concat(new[] { "Visus", "Other" }).ToArray();
            var calls = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                calls.Add(method);
                if (method == "project.tree") return TreeWithGuids(treePath);
                if (method == "objects.import")
                {
                    Assert.Equal("guid-" + (treePath.Length - 1), args["parent_guid"]);
                    return new Dictionary<string, object> { { "guid", "22222222-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                if (method == "project.export") return SnapshotReply(args, File.ReadAllText(file));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(calls.Count(call => call == "objects.import") == 1 && !calls.Contains("objects.delete") && !calls.Contains("objects.create"), string.Join(",", calls) + Json.Pretty(result));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        // --force makes a native object the IDE deleted again from its file, below its folder.
        [Fact]
        public void Force_makes_a_native_object_the_IDE_deleted_again_from_its_file()
        {
            var view = ViewFolder.Of(_root);
            var file = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(child => (string)child.Attribute("Name") == "Name" && child.Value == "Visualization")).Parent.Remove();
            var ideSnapshot = Path.Combine(_root, "ide-deleted.xml");
            document.Save(ideSnapshot);
            SyncBase.SaveStamp(StampPath(), _project, "session:changed", GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var parent = ExportCommand.Relative(view, Path.GetDirectoryName(file));
            var imports = new List<string>();
            var exports = 0;
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.export")
                {
                    if (exports++ == 0) { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                    return SnapshotReply(args, File.ReadAllText(file));
                }
                if (method == "project.tree") return Tree(parent.Split('/'));
                if (method == "objects.import")
                {
                    imports.Add(Convert.ToString(args["parent_guid"]));
                    return new Dictionary<string, object> { { "guid", "22222222-2222-2222-2222-222222222222" }, { "parent_guid", args["parent_guid"] } };
                }
                if (method == "objects.export") return NativeReply(file, Convert.ToString(((IList<object>)args["guids"])[0]));
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(new[] { "11111111-1111-1111-1111-111111111111" }.SequenceEqual(imports), Json.Pretty(result));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
        }

        // A device below a device the IDE deleted: the device above lists one module less, so
        // the IDE changed its file too. --force makes the one below again and gives the one
        // above the disk's file; it does not delete the device with all below it.
        [Fact]
        public void Force_makes_a_device_the_IDE_deleted_again_and_keeps_the_device_above_it()
        {
            var view = ViewFolder.Of(_root);
            var device = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .Single(path => path.Replace('\\', '/').EndsWith("/PLC_Stabur/.cds-object.xml", StringComparison.Ordinal));
            var child = Path.Combine(Path.GetDirectoryName(device), "Leds.xml");
            var childGuid = NativeValue(File.ReadAllText(child), "Guid");
            var deviceGuid = NativeValue(File.ReadAllText(device), "Guid");
            var document = XDocument.Load(Path.Combine(Fixture, "snapshot.xml"));
            document.Descendants().First(element => (string)element.Attribute("Name") == "MetaObject"
                && element.Elements().Any(item => (string)item.Attribute("Name") == "Guid" && item.Value == childGuid)).Parent.Remove();
            document.Descendants().Single(element => (string)element.Attribute("Name") == "Modules"
                && element.Elements().Any(item => item.Value == childGuid)).Elements().Single(item => item.Value == childGuid).Remove();
            var ideSnapshot = Path.Combine(_root, "ide-deleted.xml");
            document.Save(ideSnapshot);
            SyncBase.SaveStamp(StampPath(), _project, "session:changed", GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var calls = new List<string>();
            var exports = 0;
            var result = ImportCommand.Execute(ImportCall(new[] { "--force" }, (method, args) =>
            {
                if (method == "project.export")
                {
                    if (exports++ == 0) { File.Copy(ideSnapshot, Convert.ToString(args["path"]), true); return new Dictionary<string, object>(); }
                    return SnapshotReply(args, File.ReadAllText(child), File.ReadAllText(device));
                }
                if (method == "project.tree") return Tree(new[] { "PLC_Stabur" }, device);
                if (method == "objects.import")
                {
                    calls.Add("import " + args["parent_guid"]);
                    return new Dictionary<string, object> { { "guid", childGuid }, { "parent_guid", args["parent_guid"] } };
                }
                if (method == "objects.replace") { calls.Add("replace " + args["guid"]); return new Dictionary<string, object>(); }
                if (method == "objects.delete") { calls.Add("delete " + args["guid"]); return new Dictionary<string, object>(); }
                if (method == "objects.export")
                {
                    var guid = Convert.ToString(((IList<object>)args["guids"])[0]);
                    return NativeReply(guid == childGuid ? child : device, guid);
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.True(new[] { "import " + deviceGuid, "replace " + deviceGuid }.SequenceEqual(calls), string.Join(",", calls) + Json.Pretty(result));
        }

        // The folder no row of the plan names goes all the same: the dry run says so.
        [Fact]
        public void ADryRunNamesTheFolderItsLastObjectDeletionEmpties()
        {
            var treePath = EmptiedFolder(out var newFolder);
            var result = ImportCommand.Execute(ImportCall(new[] { "--dry-run" }, (method, args) =>
            {
                if (method == "project.tree") return TreeWithGuids(treePath);
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            var folder = string.Join("/", treePath.Take(treePath.Length - 1)) + "/";
            Assert.Equal(new[] { folder }, ((IEnumerable<object>)result["would_delete"]).Cast<string>());
            Assert.Contains("would delete " + folder + " in the IDE", ImportCommand.Build(result).Details);
            Assert.True(Directory.Exists(newFolder));
        }

        // A plain folder is on disk as its directory alone: every object of it
        // moved to another folder, and the directory gone, the import moves
        // them and deletes the folder.
        [Fact]
        public void A_plain_folder_whose_objects_all_moved_away_goes_with_its_directory()
        {
            var treePath = EmptiedFolder(out var oldFolder);
            File.Delete(Path.Combine(oldFolder, ".cds-object.xml"));
            File.WriteAllText(Path.Combine(oldFolder, "GVL_One.st"), "VAR_GLOBAL\nEND_VAR\n");
            SyncBase.Record(_root, ExportCommand.Relative(_root, ViewFolder.Of(_root)), new List<string>());
            SyncBase.SaveStamp(StampPath(), _project, _stamp, GitRepository.Run(_root, "rev-parse refs/cts/base").Trim());
            var newFolder = Path.Combine(Path.GetDirectoryName(oldFolder), "Moved");
            Directory.CreateDirectory(newFolder);
            File.WriteAllText(Path.Combine(newFolder, "GVL_One.st"), "VAR_GLOBAL\nEND_VAR\n");
            // A move leaves the directory behind, empty.
            Directory.Delete(oldFolder, true);
            Directory.CreateDirectory(oldFolder);
            var deleted = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TreeWithGuids(treePath);
                if (method == "objects.create") return new Dictionary<string, object> { { "guid", "guid-new" } };
                if (method == "objects.delete") deleted.Add(Convert.ToString(args["guid"]));
                if (method == "objects.texts") return new Dictionary<string, object> { { "objects", new object[0] } };
                if (method == "project.export")
                {
                    File.Copy(Path.Combine(Fixture, "snapshot.xml"), Convert.ToString(args["path"]), true);
                    return new Dictionary<string, object>();
                }
                return new Dictionary<string, object>();
            }));
            Assert.Equal(new[] { "guid-" + (treePath.Length - 1) }, deleted);
            Assert.Contains("EmptyAfterImport", ((IEnumerable<object>)result["deleted_objects"]).Cast<string>());
        }

        // A folder below the application whose one object, GVL_One, is gone
        // from disk since the base; its tree path down to that object.
        string[] EmptiedFolder(out string newFolder)
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var parent = Path.GetDirectoryName(appContainer);
            newFolder = Path.Combine(parent, "EmptyAfterImport");
            Directory.CreateDirectory(newFolder);
            File.Copy(appContainer, Path.Combine(newFolder, ".cds-object.xml"));
            File.WriteAllText(Path.Combine(newFolder, "GVL_One.st"), "VAR_GLOBAL\nEND_VAR\n");
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            var baseCommit = GitRepository.Run(_root, "rev-parse refs/cts/base").Trim();
            SyncBase.SaveStamp(StampPath(), _project, _stamp, baseCommit);
            File.Delete(Path.Combine(newFolder, "GVL_One.st"));
            return Path.GetRelativePath(view, parent).Replace('\\', '/').Split('/').Concat(new[] { "EmptyAfterImport", "GVL_One" }).ToArray();
        }

        [Fact]
        public void DeletesTheFolderEmptiedByItsLastXmlObjectDeletion()
        {
            var view = ViewFolder.Of(_root);
            var appContainer = Directory.GetFiles(view, ".cds-object.xml", SearchOption.AllDirectories)
                .First(path => path.Replace('\\', '/').EndsWith("/Application/.cds-object.xml", StringComparison.OrdinalIgnoreCase));
            var parent = Path.GetDirectoryName(appContainer);
            var newFolder = Path.Combine(parent, "Visus");
            Directory.CreateDirectory(newFolder);
            File.Copy(appContainer, Path.Combine(newFolder, ".cds-object.xml"));
            var screen = Directory.GetFiles(view, "Visualization.xml", SearchOption.AllDirectories).Single();
            File.WriteAllText(Path.Combine(newFolder, "Visu_One.xml"), File.ReadAllText(screen)
                .Replace("<Single Name=\"Name\" Type=\"string\">Visualization</Single>", "<Single Name=\"Name\" Type=\"string\">Visu_One</Single>"));
            SyncBase.Record(_root, ExportCommand.Relative(_root, view), new List<string>());
            var baseCommit = GitRepository.Run(_root, "rev-parse refs/cts/base").Trim();
            SyncBase.SaveStamp(StampPath(), _project, _stamp, baseCommit);
            File.Delete(Path.Combine(newFolder, "Visu_One.xml"));
            var treePath = Path.GetRelativePath(view, parent).Replace('\\', '/').Split('/').Concat(new[] { "Visus", "Visu_One" }).ToArray();
            var deleted = new List<string>();
            var result = ImportCommand.Execute(ImportCall(null, (method, args) =>
            {
                if (method == "project.tree") return TreeWithGuids(treePath);
                if (method == "objects.delete") { deleted.Add(Convert.ToString(args["guid"])); return new Dictionary<string, object>(); }
                throw new InvalidOperationException("unexpected agent call " + method);
            }));
            Assert.Equal(new[] { "guid-" + treePath.Length, "guid-" + (treePath.Length - 1) }, deleted);
            Assert.Contains("Visus", ((IEnumerable<object>)result["deleted_objects"]).Cast<string>());
            Assert.False(Directory.Exists(newFolder));
            Assert.Equal("", GitRepository.Run(_root, "ls-tree -r --name-only refs/cts/base").Split('\n').Where(path => path.Contains("/Visus/")).FirstOrDefault() ?? "");
        }

        [Fact]
        public void ComparePlanVerdictListsRefusalBeforeChangedObjectsAndNextStep()
        {
            var objects = new Dictionary<string, object>
            {
                { "modified", new List<IDictionary<string, object>> { new Dictionary<string, object> { { "name", "MAIN" }, { "path", "MAIN.st" } } } },
                { "ide_changed", new List<IDictionary<string, object>> { new Dictionary<string, object> { { "name", "FB" }, { "path", "FB.st" } } } },
            };
            var answer = ImportCommand.Build(new Dictionary<string, object>
            {
                { "summary", new Dictionary<string, object> { { "modified", 1 }, { "added", 0 }, { "deleted", 0 }, { "not_importable", 0 }, { "ide_changed", 1 } } },
                { "objects", objects }, { "refused", "changed in the IDE" },
            });
            Assert.Equal(new[] { "modified", "added", "deleted", "not_importable", "ide_changed" }, answer.Pairs.Select(pair => pair.Key));
            Assert.Equal("would be refused: changed in the IDE", answer.Details[0]);
            Assert.Equal(Verdict.Error, answer.Status);
            Assert.Equal(1, answer.ExitCode);
            Assert.Equal("modified MAIN MAIN.st", answer.Details[1]);
            Assert.Equal("ide_changed FB FB.st", answer.Details[2]);
            Assert.Contains("cts import --force", answer.Details[3]);
        }

        [Fact]
        public void ImportVerdictCountsPayloadAndReportsSaveAndPartialState()
        {
            var answer = ImportCommand.Build(new Dictionary<string, object>
            {
                { "created_text_objects", new[] { "A" } }, { "updated_text_objects", new[] { "B" } },
                { "created_native_objects", new[] { "Folder" } }, { "created_objects", new[] { "Folder" } },
                { "deleted_objects", new[] { "Old" } }, { "overwritten_ide_changes", new[] { "B" } },
                { "timings", new Dictionary<string, object> { { "total_s", 0.25 } } }, { "saved", false },
                { "partial", true }, { "partial_reason", "read-back incomplete" },
            });
            Assert.Equal(new[] { "text=2", "native=1", "created=1", "deleted=1", "overwritten=1", "s=0.25", "saved=False" },
                answer.Pairs.Select(pair => pair.Key + "=" + Convert.ToString(pair.Value)));
            Assert.Equal(Verdict.Partial, answer.Status);
            Assert.Equal(2, answer.ExitCode);
            Assert.DoesNotContain(answer.Details, line => line.Contains("unsaved"));
        }

        [Fact]
        public void SyncAnswerNamesTheDirectionEachChangeTook()
        {
            var answer = ImportCommand.Build(new Dictionary<string, object>
            {
                { "syncing", true }, { "updated_text_objects", new[] { "DiskText" } },
                { "to_disk", new[] { "IdeText.st" } }, { "merged", new[] { "Both" } },
            });
            Assert.Contains("disk -> IDE updated DiskText", answer.Details);
            Assert.Contains("IDE -> disk IdeText.st", answer.Details);
            Assert.Contains("merged Both", answer.Details);
        }

        static IDictionary<string, object> TreeWithGuids(string[] path)
        {
            var root = new Dictionary<string, object> { { "name", "demo" }, { "children", new List<IDictionary<string, object>>() } };
            var node = root;
            for (var index = 0; index < path.Length; index++)
            {
                var child = new Dictionary<string, object> { { "name", path[index] }, { "guid", "guid-" + (index + 1) }, { "children", new List<IDictionary<string, object>>() } };
                if (index == path.Length - 2) child["type"] = "738bea1e-99bb-4f04-90bb-a7a567e74e3a";
                ((IList<IDictionary<string, object>>)node["children"]).Add(child);
                node = child;
            }
            return root;
        }

        // The tree with *path* as the object of *file*, by its guid.
        static IDictionary<string, object> Tree(string[] path, string file)
        {
            var tree = Tree(path);
            IDictionary<string, object> leaf = tree;
            while (((IList<IDictionary<string, object>>)leaf["children"]).Count > 0) leaf = ((IList<IDictionary<string, object>>)leaf["children"])[0];
            leaf["guid"] = NativeValue(File.ReadAllText(file), "Guid");
            return tree;
        }

        static IDictionary<string, object> Tree(string[] path)
        {
            var root = new Dictionary<string, object> { { "name", "demo" }, { "children", new List<IDictionary<string, object>>() } };
            var node = root;
            foreach (var name in path)
            {
                var children = (IList<IDictionary<string, object>>)node["children"];
                var child = new Dictionary<string, object> { { "name", name }, { "guid", "guid-" + (node == root ? 1 : ((IList<IDictionary<string, object>>)node["children"]).Count + 1) }, { "children", new List<IDictionary<string, object>>() } };
                children.Add(child);
                node = child;
            }
            node["guid"] = "11111111-1111-1111-1111-111111111111";
            return root;
        }

        // The view's tree with M_Toggle in a folder "Service members" below FB_Valve, as the IDE shows it.
        static IDictionary<string, object> TreeWithToggleInFolder(string view)
        {
            var tree = ViewTree(view);
            IDictionary<string, object> Find(IDictionary<string, object> node, string name) => node["name"].Equals(name) ? node
                : ((IList<IDictionary<string, object>>)node["children"]).Select(child => Find(child, name)).FirstOrDefault(found => found != null);
            var valve = Find(tree, "FB_Valve");
            valve["type"] = "6f9dac99-8de1-4efc-8465-68ac443b7d08";
            var members = (IList<IDictionary<string, object>>)valve["children"];
            var toggle = members.Single(child => child["name"].Equals("M_Toggle"));
            members.Remove(toggle);
            members.Add(new Dictionary<string, object> { { "name", "Service members" }, { "guid", "f0000000-0000-0000-0000-000000000001" }, { "type", ObjectKinds.FolderType },
                { "children", new List<IDictionary<string, object>> { toggle } } });
            return tree;
        }

        // The IDE tree a dry run reads: every object of the view, where the view has it.
        static IDictionary<string, object> ViewTree(string view)
        {
            var root = new Dictionary<string, object> { { "name", "demo" }, { "children", new List<IDictionary<string, object>>() } };
            var count = 0;
            foreach (var item in StViewReader.Read(view).Objects)
            {
                var node = (IDictionary<string, object>)root;
                foreach (var name in item.Path)
                {
                    var children = (IList<IDictionary<string, object>>)node["children"];
                    var child = children.FirstOrDefault(candidate => Equals(candidate["name"], name));
                    if (child == null)
                    {
                        child = new Dictionary<string, object> { { "name", name }, { "guid", new Guid(++count, 0, 0, new byte[8]).ToString() }, { "children", new List<IDictionary<string, object>>() } };
                        children.Add(child);
                    }
                    node = child;
                }
            }
            return root;
        }

        CliCall ImportCall(string[] flags, Func<string, IDictionary<string, object>, IDictionary<string, object>> fake, bool online = false, IEnumerable<string> deny = null, string ideStamp = null)
        {
            return Call("import", flags, fake, online, deny, ideStamp);
        }

        CliCall SyncCall(string[] flags, Func<string, IDictionary<string, object>, IDictionary<string, object>> fake, bool online = false, IEnumerable<string> deny = null, string ideStamp = null)
        {
            return Call("sync", flags, fake, online, deny, ideStamp);
        }

        CliCall Call(string commandName, string[] flags, Func<string, IDictionary<string, object>, IDictionary<string, object>> fake, bool online, IEnumerable<string> deny, string ideStamp)
        {
            var command = CliCommands.All.Single(item => item.Name == commandName);
            var args = new[] { commandName }.Concat(flags ?? Array.Empty<string>()).ToArray();
            var options = CliOptions.Parse(args, null, command);
            var project = new Dictionary<string, object> { { "path", _project }, { "sync_folder", _root } };
            var hello = new Hello(42, new Dictionary<string, object> { { "project", project }, { "ide_stamp", ideStamp ?? _stamp } });
            // Each reply crosses JSON as on the pipe: arrays arrive as List<object>.
            return new CliCall(command, options, hello, 30, (method, args) => (IDictionary<string, object>)Json.Parse(Json.Serialize(method == "project.status"
                ? new Dictionary<string, object> { { "plc", new Dictionary<string, object> { { "online", online } } } }
                : method == "project.permissions" ? new Dictionary<string, object> { { "deny", (deny ?? Enumerable.Empty<string>()).Cast<object>().ToList() } }
                : method == "project.source" ? Marked(Convert.ToString(args["source"]))
                : method == "objects.export" && args.ContainsKey("known") ? Restamped((IDictionary<string, object>)args["known"])
                : method == "hello" ? new Dictionary<string, object> { { "ide_stamp", _editedMeanwhile ? "edited" : ideStamp ?? _stamp } }
                : fake(method, args))));
        }

        // Someone edits every object in the IDE while an import plans.
        bool _editedMeanwhile;

        // The check before an import writes: each object as the plan read it,
        // or restamped by _editedMeanwhile.
        IDictionary<string, object> Restamped(IDictionary<string, object> known) => new Dictionary<string, object>
        {
            { "objects", known.Select(pair => (object)(_editedMeanwhile
                ? new Dictionary<string, object> { { "guid", pair.Key }, { "timestamp", Convert.ToInt64(pair.Value) + 1 }, { "meta", "" }, { "object", "" } }
                : new Dictionary<string, object> { { "guid", pair.Key }, { "timestamp", pair.Value }, { "unchanged", true } })).ToList() },
        };

        // The labels `project.source` was given, in order.
        readonly List<string> _sources = new List<string>();

        IDictionary<string, object> Marked(string source)
        {
            _sources.Add(source);
            return new Dictionary<string, object> { { "changed", true } };
        }

        void Export(Func<string, IDictionary<string, object>, IDictionary<string, object>> fake)
        {
            var command = CliCommands.All.Single(item => item.Name == "export");
            var options = CliOptions.Parse(new[] { "export" }, null, command);
            var project = new Dictionary<string, object> { { "path", _project }, { "sync_folder", _root } };
            var hello = new Hello(42, new Dictionary<string, object> { { "project", project }, { "ide_stamp", _stamp } });
            ExportCommand.Execute(new CliCall(command, options, hello, 30, fake));
        }

        string StampPath() => Path.Combine(GitRepository.Run(_root, "rev-parse --absolute-git-dir").Trim(), "cts", "ide-stamp.json");
        void Git(string args) => GitRepository.Run(_root, args);
        void Peer(string args) => GitRepository.Run(_peer, args);
        public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } try { Directory.Delete(_peer, true); } catch (IOException) { } }

        [Fact]
        public void A_commit_says_the_IDE_project_stays_unsaved()
        {
            var data = new Dictionary<string, object>
            {
                { "committed", true }, { "commit", "fc7a965fbb2e" }, { "branch", "master" }, { "files", 1 }, { "differ", 0 }, { "ide_unsaved", true },
            };
            var answer = CommitCommand.Command.Build(data);
            Assert.DoesNotContain(answer.Pairs, pair => pair.Key == "ide_differs");
            Assert.Equal("the IDE project stays unsaved: the commit holds the folder's files, not the project file; cts save when the engineer wants it saved", answer.Details.Last());
            data.Remove("ide_unsaved");
            Assert.DoesNotContain(CommitCommand.Command.Build(data).Details, line => line.Contains("stays unsaved"));
        }

        [Fact]
        public void A_commit_of_a_disk_the_IDE_differs_from_warns_and_still_commits()
        {
            var data = new Dictionary<string, object> { { "committed", true }, { "commit", "fc7a965fbb2e" }, { "branch", "master" }, { "files", 2 }, { "differ", 3 } };
            var answer = CommitCommand.Command.Build(data);
            Assert.Equal("ok", answer.Status);
            Assert.Contains(answer.Pairs, pair => pair.Key == "ide_differs" && Equals(pair.Value, 3));
            Assert.StartsWith("[WARN] the IDE and the disk differ in 3 object(s)", answer.Details.Single());
        }
    }
}
