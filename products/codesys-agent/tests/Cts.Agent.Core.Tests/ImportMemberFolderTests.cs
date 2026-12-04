using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Cts.Cli;
using Cts.Sync;
using Xunit;

namespace Cts.Agent.Tests
{
    // Folders below a POU (a method in a folder inside its function block),
    // against an IDE whose tree and export are one project, as CODESYS's are.
    public sealed partial class ImportCommandTests
    {
        const string ServiceGuid = "f0000000-0000-0000-0000-000000000001";

        // A folder's name may hold a dot or a character no file name holds: its
        // file (FB_Valve.v1.0.xml, FB_Valve.A_B.xml) keeps the real name, which
        // the folder the import makes gets: one folder, not one per dot, not
        // one named as the file.
        [Theory]
        [InlineData("v1.0", "FB_Valve.v1.0.xml")]
        [InlineData("A:B", "FB_Valve.A_B.xml")]
        public void ImportMakesAFolderBelowAPouWithTheNameItsFileHolds(string name, string fileName)
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            branch.Move(branch.GuidOf("M_Toggle"), branch.AddFolder(name, ServiceGuid, branch.GuidOf("FB_Valve")));
            CheckOut(branch);
            Assert.True(File.Exists(Path.Combine(ValveDirectory, fileName)), string.Join(", ", Directory.GetFiles(ValveDirectory).Select(Path.GetFileName)));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Single(ide.Calls, call => IsFolderCreation(call));
            Assert.Single(ide.Calls, call => IsFolderCreation(call, name) && call.Contains(" guid=" + ServiceGuid + " ", StringComparison.Ordinal)
                && call.Contains(" parent_guid=" + ide.GuidOf("FB_Valve") + " ", StringComparison.Ordinal));
            Assert.Equal(new[] { fileName }, Directory.GetFiles(ValveDirectory, "FB_Valve.*.xml").Select(Path.GetFileName));
            AssertInStep(ide);
        }

        // A branch whose member went into folders below its POU brings both the
        // pragma and each folder's file (FB_Valve.Service.Old.xml).  The import
        // makes each folder the IDE lacks once, below its parent, with the guid
        // its file names, and puts the member into the inner one; a folder the
        // IDE already has stays, also with a guid of its own, which its file on
        // disk then takes.  Disk, base and IDE agree after, and no
        // Name/.cds-object.xml appears.
        [Theory]
        [InlineData("Service members", false, false)]
        [InlineData("Service/Old", false, false)]
        [InlineData("Service/Old", true, true)]
        [InlineData("Service/Old", true, false)]
        public void ImportMakesTheFoldersBelowAPouABranchBringsOnceAndKeepsTheirFiles(string folder, bool ideHasTheOuter, bool sameGuid)
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            var names = folder.Split('/');
            var guids = names.Select((name, index) => "f0000000-0000-0000-0000-00000000000" + (index + 1)).ToArray();
            for (var index = 0; index < names.Length; index++) branch.AddFolder(names[index], guids[index], index == 0 ? valve : guids[index - 1]);
            branch.Move(branch.GuidOf("M_Toggle"), guids.Last());
            var ideOuter = sameGuid ? guids[0] : "f0000000-0000-0000-0000-0000000000aa";
            if (ideHasTheOuter) ide.AddFolder(names[0], ideOuter, valve);
            CheckOut(branch);
            var files = names.Select((name, index) => "FB_Valve." + string.Join(".", names.Take(index + 1)) + ".xml").ToArray();
            Assert.All(files, file => Assert.True(File.Exists(Path.Combine(ValveDirectory, file)), file));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.import ", StringComparison.Ordinal));
            for (var index = 0; index < names.Length; index++)
                Assert.Equal(index == 0 && ideHasTheOuter ? 0 : 1, ide.Calls.Count(call => IsFolderCreation(call, names[index])
                    && call.Contains(" guid=" + guids[index] + " ", StringComparison.Ordinal)
                    && call.Contains(" parent_guid=" + (index == 0 ? valve : index == 1 && ideHasTheOuter ? ideOuter : guids[index - 1]) + " ", StringComparison.Ordinal)));
            Assert.Equal(names.Length - (ideHasTheOuter ? 1 : 0), ide.Calls.Count(call => IsFolderCreation(call)));
            Assert.Single(ide.Calls, call => call.StartsWith("objects.move ", StringComparison.Ordinal) && call.Contains(" parent_guid=" + guids.Last() + " ", StringComparison.Ordinal));
            Assert.All(files, file => Assert.True(File.Exists(Path.Combine(ValveDirectory, file)), file));
            Assert.False(Directory.Exists(Path.Combine(ValveDirectory, "FB_Valve")), "no FB_Valve directory");
            AssertInStep(ide);
        }

        // A folder below a POU whose outer folder's file is gone from the disk
        // (FB_Valve.Service.Old.xml without FB_Valve.Service.xml): the outer
        // folder is read from the file name, made below the POU, and the inner
        // one below it with its file's guid, once each.
        [Fact]
        public void ImportReadsAnOuterFolderBelowAPouWhoseFileIsGoneFromTheFileName()
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            var service = branch.AddFolder("Service", ServiceGuid, branch.GuidOf("FB_Valve"));
            branch.Move(branch.GuidOf("M_Toggle"), branch.AddFolder("Old", "f0000000-0000-0000-0000-000000000002", service));
            CheckOut(branch);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Equal(2, ide.Calls.Count(call => IsFolderCreation(call)));
            var made = ide.Calls.Single(call => IsFolderCreation(call, "Service") && call.Contains(" parent_guid=" + ide.GuidOf("FB_Valve") + " ", StringComparison.Ordinal));
            Assert.DoesNotContain(" guid=", made.Replace(" parent_guid=", " "), StringComparison.Ordinal);
            Assert.Single(ide.Calls, call => IsFolderCreation(call, "Old") && call.Contains(" guid=f0000000-0000-0000-0000-000000000002 ", StringComparison.Ordinal)
                && call.Contains(" parent_guid=" + ide.GuidOf("Service") + " ", StringComparison.Ordinal));
            AssertInStep(ide);
        }

        // A POU renamed on disk takes the folder below it along: the IDE's folder
        // stays below the renamed POU, and its file, renamed with the POU's, goes
        // to the sync base in place of the old one.
        [Fact]
        public void ImportOfARenamedPouKeepsTheFolderBelowItAndItsFile()
        {
            var ide = FixtureIde();
            ide.Move(ide.GuidOf("M_Toggle"), ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            ExportFrom(ide);
            var branch = FixtureIde();
            branch.Move(branch.GuidOf("M_Toggle"), branch.AddFolder("Service", ServiceGuid, branch.GuidOf("FB_Valve")));
            branch.Rename(branch.GuidOf("FB_Valve"), "FB_Pump");
            CheckOut(branch);
            Assert.True(File.Exists(Path.Combine(ValveDirectory, "FB_Pump.Service.xml")));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Single(ide.Calls, call => call.StartsWith("objects.rename ", StringComparison.Ordinal) && call.Contains(" name=FB_Pump ", StringComparison.Ordinal));
            Assert.DoesNotContain(ide.Calls, call => IsFolderCreation(call) || call.StartsWith("objects.delete ", StringComparison.Ordinal));
            AssertInStep(ide);
        }

        // A POU renamed on disk whose folder's file the disk deleted, the member
        // out of it: the IDE's POU is renamed, the member moved out and the
        // folder deleted.
        [Fact]
        public void ImportOfARenamedPouDeletesTheFolderBelowItWhoseFileTheDiskDeleted()
        {
            var ide = FixtureIde();
            var toggle = ide.GuidOf("M_Toggle");
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            ExportFrom(ide);
            var branch = FixtureIde();
            branch.Rename(branch.GuidOf("FB_Valve"), "FB_Pump");
            CheckOut(branch);
            Assert.Empty(Directory.GetFiles(ValveDirectory, "FB_Pump.*.xml"));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(ide.Has(ServiceGuid));
            Assert.True(ide.Has(toggle));
            AssertInStep(ide);
        }

        // The IDE deleted the folders below a POU, the member in them with them:
        // --force makes each folder again below its parent with the guid its file
        // names, the member again inside, as the disk has them.
        [Theory]
        [InlineData("Service")]
        [InlineData("Service/Old")]
        public void ImportForceMakesTheFoldersBelowAPouTheIdeDeletedAgain(string folder)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            var names = folder.Split('/');
            var guids = names.Select((name, index) => "f0000000-0000-0000-0000-00000000000" + (index + 1)).ToArray();
            for (var index = 0; index < names.Length; index++) ide.AddFolder(names[index], guids[index], index == 0 ? valve : guids[index - 1]);
            ide.Move(ide.GuidOf("M_Toggle"), guids.Last());
            ExportFrom(ide);
            ide.Delete(guids[0]);
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.import ", StringComparison.Ordinal));
            for (var index = 0; index < names.Length; index++)
                Assert.Single(ide.Calls, call => IsFolderCreation(call, names[index]) && call.Contains(" guid=" + guids[index] + " ", StringComparison.Ordinal)
                    && call.Contains(" parent_guid=" + (index == 0 ? valve : guids[index - 1]) + " ", StringComparison.Ordinal));
            Assert.Equal(names.Length, ide.Calls.Count(call => IsFolderCreation(call)));
            AssertInStep(ide);
        }

        // An empty folder below a POU the IDE deleted, alone or with its POU:
        // --force makes it again below the POU, the POU first when it went too,
        // and its dry run names it made.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportForceMakesAnEmptyFolderBelowAPouTheIdeDeletedAgain(bool withThePou)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.AddFolder("Service", ServiceGuid, valve);
            ExportFrom(ide);
            ide.Delete(withThePou ? valve : ServiceGuid);
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.Contains(((System.Collections.IEnumerable)dry["created_objects"]).Cast<IDictionary<string, object>>(), made => Equals(made["name"], "Service"));
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            var pou = ide.GuidOf("FB_Valve");
            Assert.Single(ide.Calls, call => IsFolderCreation(call, "Service") && call.Contains(" guid=" + ServiceGuid + " ", StringComparison.Ordinal)
                && call.Contains(" parent_guid=" + pou + " ", StringComparison.Ordinal));
            Assert.True(ide.Has(ServiceGuid));
            // This IDE makes a property again without the accessors CODESYS gives it.
            if (!withThePou) AssertInStep(ide);
        }

        // The same for a POU kept as XML (a ladder one, FB_Valve.xml beside
        // FB_Valve.Service.xml): --force imports the POU first when the IDE
        // deleted it too, then makes the folder below it (issue 80).
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportForceMakesAnEmptyFolderBelowAGraphicalPouTheIdeDeletedAgain(bool withThePou)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.MakeGraphical(valve);
            ide.AddFolder("Service", ServiceGuid, valve);
            ExportFrom(ide);
            Assert.True(File.Exists(Path.Combine(ValveDirectory, "FB_Valve.xml")), string.Join(", ", Directory.GetFiles(ValveDirectory).Select(Path.GetFileName)));
            Assert.True(File.Exists(Path.Combine(ValveDirectory, "FB_Valve.Service.xml")));
            ide.Delete(withThePou ? valve : ServiceGuid);
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.Contains(((System.Collections.IEnumerable)dry["created_objects"]).Cast<IDictionary<string, object>>(), made => Equals(made["name"], "Service"));
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Empty((System.Collections.IEnumerable)result["unapplied_objects"]);
            var pou = ide.GuidOf("FB_Valve");
            Assert.Single(ide.Calls, call => IsFolderCreation(call, "Service") && call.Contains(" guid=" + ServiceGuid + " ", StringComparison.Ordinal)
                && call.Contains(" parent_guid=" + pou + " ", StringComparison.Ordinal));
            Assert.True(ide.Has(ServiceGuid));
            AssertInStep(ide);
        }

        // A member kept as XML (a ladder method) in a folder below its POU,
        // FB_Valve.Service.M_Toggle.xml, whose object the IDE deleted, alone,
        // with its folder or with its POU (one in ST or a ladder one): --force
        // makes it again in that folder, the POU and the folder first.
        [Theory]
        [InlineData("member", false)]
        [InlineData("member", true)]
        [InlineData("folder", false)]
        [InlineData("folder", true)]
        [InlineData("pou", false)]
        [InlineData("pou", true)]
        public void ImportForceMakesAGraphicalMemberInAFolderBelowItsPouAgain(string deleted, bool ladderPou)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            var toggle = ide.GuidOf("M_Toggle");
            if (ladderPou) ide.MakeGraphical(valve);
            ide.MakeGraphical(toggle);
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            Assert.True(File.Exists(Path.Combine(ValveDirectory, "FB_Valve.Service.M_Toggle.xml")), string.Join(", ", Directory.GetFiles(ValveDirectory).Select(Path.GetFileName)));
            ide.Delete(deleted == "member" ? toggle : deleted == "folder" ? ServiceGuid : valve);
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.Contains(((System.Collections.IEnumerable)dry["created_objects"]).Cast<IDictionary<string, object>>(), made => Equals(made["name"], "M_Toggle"));
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Empty((System.Collections.IEnumerable)result["unapplied_objects"]);
            Assert.Equal(ServiceGuid, ide.ViewParentOf(ide.GuidOf("M_Toggle")), ignoreCase: true);
            AssertInStep(ide);
        }

        // A property in a folder below a POU kept as XML, its file and those
        // of its accessors FB_Valve.Service.P_Open(.Get).xml, which the IDE
        // deleted, alone or with its folder: --force makes it again there,
        // its accessors below it.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportForceMakesAPropertyInAFolderBelowAGraphicalPouAgain(bool withTheFolder)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            var open = ide.GuidOf("P_Open");
            ide.MakeGraphical(valve);
            ide.Move(open, ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            Assert.True(File.Exists(Path.Combine(ValveDirectory, "FB_Valve.Service.P_Open.Get.xml")), string.Join(", ", Directory.GetFiles(ValveDirectory).Select(Path.GetFileName)));
            ide.Delete(withTheFolder ? ServiceGuid : open);
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Empty((System.Collections.IEnumerable)result["unapplied_objects"]);
            Assert.Equal(ServiceGuid, ide.ViewParentOf(ide.GuidOf("P_Open")), ignoreCase: true);
            AssertInStep(ide);
        }

        // A branch that moves a member kept as XML between the folders below
        // its POU, its file FB_Valve.M_Toggle.xml become
        // FB_Valve.Service.M_Toggle.xml or back: the import moves the IDE's
        // object, which a replace from its file leaves where it is, making the
        // folder it goes into and deleting one the branch deleted.
        [Theory]
        [InlineData("into a new folder", false)]
        [InlineData("into a new folder", true)]
        [InlineData("into an inner folder", false)]
        [InlineData("into an inner folder", true)]
        [InlineData("out of a kept folder", false)]
        [InlineData("out of a kept folder", true)]
        [InlineData("out of a deleted folder", false)]
        [InlineData("out of a deleted folder", true)]
        public void ImportMovesAGraphicalMemberToTheFolderItsFileNames(string move, bool ladderPou)
        {
            const string innerGuid = "f0000000-0000-0000-0000-0000000000a2";
            var ide = FixtureIde();
            var branch = FixtureIde();
            foreach (var side in new[] { ide, branch })
            {
                if (ladderPou) side.MakeGraphical(side.GuidOf("FB_Valve"));
                side.MakeGraphical(side.GuidOf("M_Toggle"));
            }
            var valve = ide.GuidOf("FB_Valve");
            var toggle = ide.GuidOf("M_Toggle");
            if (move != "into a new folder") ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            if (move == "into a new folder") branch.Move(toggle, branch.AddFolder("Service", ServiceGuid, valve));
            if (move == "into an inner folder") branch.Move(toggle, branch.AddFolder("Inner", innerGuid, branch.AddFolder("Service", ServiceGuid, valve)));
            if (move == "out of a kept folder") branch.AddFolder("Service", ServiceGuid, valve);
            CheckOut(branch);
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Empty((System.Collections.IEnumerable)result["unapplied_objects"]);
            Assert.Equal(move.StartsWith("out", StringComparison.Ordinal) ? valve : move == "into an inner folder" ? innerGuid : ServiceGuid, ide.ViewParentOf(toggle), ignoreCase: true);
            Assert.Equal(move != "out of a deleted folder", ide.Has(ServiceGuid));
            AssertInStep(ide);
        }

        // A branch that renamed a folder below a POU, FB_Valve.Service.xml now
        // FB_Valve.Tools.xml of the same guid: the import renames the IDE's
        // folder, the member in it, where it made another and left the old one
        // empty; the dry run names no folder made.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportRenamesAFolderBelowAPouABranchRenamed(bool graphicalMember)
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            if (graphicalMember)
                foreach (var side in new[] { ide, branch }) side.MakeGraphical(side.GuidOf("M_Toggle"));
            var valve = ide.GuidOf("FB_Valve");
            var toggle = ide.GuidOf("M_Toggle");
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            branch.Move(toggle, branch.AddFolder("Tools", ServiceGuid, valve));
            CheckOut(branch);
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.DoesNotContain(((System.Collections.IEnumerable)dry["created_objects"]).Cast<IDictionary<string, object>>(), made => Equals(made["name"], "Tools"));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Empty((System.Collections.IEnumerable)result["unapplied_objects"]);
            Assert.DoesNotContain(ide.Calls, call => IsFolderCreation(call));
            Assert.Equal(ServiceGuid, ide.GuidOf("Tools"), ignoreCase: true);
            Assert.Equal(ServiceGuid, ide.ViewParentOf(toggle), ignoreCase: true);
            AssertInStep(ide);
        }

        // An empty folder below a POU kept as XML whose file the disk deleted
        // goes in the IDE too, as one below a POU in ST does.
        [Fact]
        public void ImportDeletesAnEmptyFolderBelowAGraphicalPouTheDiskDeleted()
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.MakeGraphical(valve);
            ide.AddFolder("Service", ServiceGuid, valve);
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(ide.Has(ServiceGuid));
            AssertInStep(ide);
        }

        // A branch that brings only an empty folder below a POU: the folder the
        // import makes is a change of the project, which --save saves and the
        // answer names as made.
        [Fact]
        public void ImportSavesAndNamesAFolderBelowAPouItMakes()
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            branch.AddFolder("Service", ServiceGuid, branch.GuidOf("FB_Valve"));
            CheckOut(branch);
            var result = RunOn(ide, "import", "--save");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Single(ide.Calls, call => IsFolderCreation(call, "Service"));
            Assert.Equal(true, result["saved"]);
            Assert.Contains(ide.Calls, call => call.StartsWith("project.save ", StringComparison.Ordinal));
            Assert.Contains("Service", ((System.Collections.IEnumerable)result["created_native_objects"]).Cast<object>().Select(Convert.ToString));
            Assert.Contains(((System.Collections.IEnumerable)result["created_objects"]).Cast<IDictionary<string, object>>(),
                made => Equals(made["name"], "Service") && Equals(made["path"], "PLC_Stabur/Plc Logic/Application/FB_Valve.Service.xml"));
            AssertInStep(ide);
        }

        // A folder below a POU the IDE deleted has no place to go: the dry run
        // refuses as the import does, before anything changes.
        [Fact]
        public void ImportAndItsDryRunRefuseAFolderBelowAPouTheIdeDeleted()
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            branch.AddFolder("Service", ServiceGuid, branch.GuidOf("FB_Valve"));
            CheckOut(branch);
            ide.Delete(ide.GuidOf("FB_Valve"));
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("FB_Valve.Service.xml", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
        }

        // A folder beside a POU whose name starts with the POU's (FB_Valve.Backup
        // in Application, its file FB_Valve.Backup.xml) is made where its file
        // says it is, not below the POU.
        [Fact]
        public void ImportMakesAFolderNamedAfterAPouBesideItNotBelowIt()
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            branch.AddFolder("FB_Valve.Backup", ServiceGuid, branch.GuidOf("Application"));
            CheckOut(branch);
            Assert.True(File.Exists(Path.Combine(ValveDirectory, "FB_Valve.Backup.xml")));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Single(ide.Calls, call => IsFolderCreation(call));
            Assert.Single(ide.Calls, call => IsFolderCreation(call, "FB_Valve.Backup") && call.Contains(" parent_guid=" + ide.GuidOf("Application") + " ", StringComparison.Ordinal));
            AssertInStep(ide);
        }

        // A branch that took the member out of the folders below its POU and
        // deleted them, their files gone: as a folder whose directory is gone,
        // the import moves the member out first, then deletes each folder,
        // the inner one first, and never the member.  An empty folder goes too,
        // also when the IDE is unchanged since the last export and cts reads
        // the IDE's files from the sync base instead of an export.
        [Theory]
        [InlineData("Service", true, false)]
        [InlineData("Service/Old", true, false)]
        [InlineData("Service", false, false)]
        [InlineData("Service", true, true)]
        public void ImportDeletesTheFoldersBelowAPouTheDiskDeletedOnceTheMemberIsOut(string folder, bool withMember, bool ideUnchanged)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            var toggle = ide.GuidOf("M_Toggle");
            var names = folder.Split('/');
            var guids = names.Select((name, index) => "f0000000-0000-0000-0000-00000000000" + (index + 1)).ToArray();
            for (var index = 0; index < names.Length; index++) ide.AddFolder(names[index], guids[index], index == 0 ? valve : guids[index - 1]);
            if (withMember) ide.Move(toggle, guids.Last());
            ExportFrom(ide);
            CheckOut(FixtureIde());
            Assert.Empty(Directory.GetFiles(ValveDirectory, "FB_Valve.*.xml"));
            var result = ideUnchanged ? RunOnUnchanged(ide, "import") : RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Equal(guids.Reverse(), ide.Calls.Where(call => call.StartsWith("objects.delete ", StringComparison.Ordinal))
                .Select(call => call.Split(' ').Single(part => part.StartsWith("guid=", StringComparison.Ordinal)).Substring("guid=".Length)));
            Assert.All(guids, guid => Assert.False(ide.Has(guid), guid));
            Assert.True(ide.Has(toggle));
            if (withMember)
                Assert.True(ide.Calls.FindIndex(call => call.StartsWith("objects.move ", StringComparison.Ordinal) && call.Contains(" guid=" + toggle + " ", StringComparison.Ordinal))
                    < ide.Calls.FindIndex(call => call.StartsWith("objects.delete ", StringComparison.Ordinal)));
            Assert.Contains("FB_Valve." + names[0], ((System.Collections.IEnumerable)result["deleted_objects"]).Cast<object>().Select(Convert.ToString));
            AssertInStep(ide);
        }

        // A folder below a POU whose file is gone while the member's text keeps
        // it there (its Folder pragma names it), or while the IDE has a member
        // in it the disk does not: deleting the folder would take the member
        // along, so the import and its dry run refuse, naming the member.
        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void ImportRefusesToDeleteAFolderBelowAPouThatStillHoldsAMember(bool onlyTheIdeHasIt, bool ideUnchanged)
        {
            var ide = FixtureIde();
            var service = ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ide.Move(ide.GuidOf("M_Toggle"), service);
            if (onlyTheIdeHasIt)
            {
                var old = FixtureIde();
                old.AddFolder("Service", ServiceGuid, old.GuidOf("FB_Valve"));
                old.Delete(old.GuidOf("M_Toggle"));
                ExportFrom(old);
            }
            else ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var dry = ideUnchanged ? RunOnUnchanged(ide, "import", "--dry-run") : RunOn(ide, "import", "--dry-run");
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => ideUnchanged ? RunOnUnchanged(ide, "import") : RunOn(ide, "import"));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("FB_Valve.Service.xml", failure.Message);
            Assert.Contains("M_Toggle", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            Assert.True(ide.Has(ServiceGuid));
        }

        // The disk deleted the outer folder's file but kept the inner one's: the
        // inner folder would go with the outer, so the import refuses, naming
        // the file it keeps.
        [Fact]
        public void ImportRefusesToDeleteAFolderBelowAPouWhoseInnerFoldersFileTheDiskKeeps()
        {
            var ide = FixtureIde();
            var service = ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ide.AddFolder("Old", "f0000000-0000-0000-0000-000000000002", service);
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Contains("FB_Valve.Service.Old.xml", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.delete ", StringComparison.Ordinal));
            Assert.True(ide.Has(ServiceGuid));
        }

        // The IDE made a folder inside the one below a POU whose file the disk
        // deleted: deleting the outer folder would take it along, so the import
        // refuses, naming it; --force deletes both.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportDeletesAFolderBelowAPouHoldingAFolderOnlyTheIdeHasOnlyWithForce(bool force)
        {
            var ide = FixtureIde();
            ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            const string oldGuid = "f0000000-0000-0000-0000-000000000002";
            ide.AddFolder("Old", oldGuid, ServiceGuid);
            if (!force)
            {
                var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
                Assert.Contains("holds Old", failure.Message);
                Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.delete ", StringComparison.Ordinal));
                Assert.True(ide.Has(oldGuid));
                return;
            }
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(ide.Has(ServiceGuid));
            Assert.False(ide.Has(oldGuid));
            AssertInStep(ide);
        }

        // A folder below a POU holding a graphical member, kept as XML: the disk
        // deleted the member's file, or both files, so the import deletes the
        // member and the folder with it, not refusing for a member the disk
        // does not have, also when the IDE is unchanged since the last export
        // and compare names no guid for a file the disk deleted.  The answer
        // names what it deleted as its dry run does, each by its file's name.
        [Theory]
        [InlineData(true, false)]
        [InlineData(true, true)]
        [InlineData(false, false)]
        [InlineData(false, true)]
        public void ImportDeletesAFolderBelowAPouWithTheGraphicalMemberTheDiskDeletedInIt(bool withTheFolder, bool ideUnchanged)
        {
            var ide = FixtureIde();
            var toggle = ide.GuidOf("M_Toggle");
            ide.MakeGraphical(toggle);
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.M_Toggle.xml"));
            if (withTheFolder) File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var dry = ideUnchanged ? RunOnUnchanged(ide, "import", "--dry-run") : RunOn(ide, "import", "--dry-run");
            var result = ideUnchanged ? RunOnUnchanged(ide, "import") : RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.Equal(((IEnumerable<object>)((IDictionary<string, object>)dry["objects"])["deleted"]).Cast<IDictionary<string, object>>().Select(row => Convert.ToString(row["name"])).OrderBy(name => name, StringComparer.Ordinal),
                ((IEnumerable<object>)result["deleted_objects"]).Select(Convert.ToString).OrderBy(name => name, StringComparer.Ordinal));
            Assert.False(ide.Has(toggle));
            Assert.Equal(!withTheFolder, ide.Has(ServiceGuid));
            AssertInStep(ide);
        }

        // The IDE moved the member into the folder since the last sync while the
        // disk deleted the folder's file: the import leaves what only the IDE
        // changed, so deleting the folder would take the member along; the
        // import and its dry run refuse alike, naming the member, and --force,
        // which takes the disk's text, moves it out and deletes the folder.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportAndItsDryRunRefuseToDeleteAFolderBelowAPouTheIdeMovedAMemberInto(bool force)
        {
            var old = FixtureIde();
            old.AddFolder("Service", ServiceGuid, old.GuidOf("FB_Valve"));
            ExportFrom(old);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var ide = FixtureIde();
            var toggle = ide.GuidOf("M_Toggle");
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            var flags = force ? new[] { "--force" } : Array.Empty<string>();
            var dry = RunOn(ide, "import", flags.Append("--dry-run").ToArray());
            if (force)
            {
                Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
                var result = RunOn(ide, "import", flags);
                Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
                Assert.False(ide.Has(ServiceGuid));
                Assert.True(ide.Has(toggle));
                AssertInStep(ide);
                return;
            }
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("M_Toggle", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.delete ", StringComparison.Ordinal) || call.StartsWith("objects.move ", StringComparison.Ordinal));
            Assert.True(ide.Has(ServiceGuid));
        }

        // The IDE made a folder below a POU the disk does not have, or changed
        // one whose file the disk deleted: --force deletes it, the member in it
        // moved out first; without --force the import leaves the IDE's new
        // folder and refuses the changed one.
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void ImportForceDeletesAFolderBelowAPouTheDiskDoesNotHave(bool changedInTheIde, bool force)
        {
            var old = FixtureIde();
            if (changedInTheIde) old.AddFolder("Service", ServiceGuid, old.GuidOf("FB_Valve"));
            ExportFrom(old);
            if (changedInTheIde) File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var ide = FixtureIde();
            var toggle = ide.GuidOf("M_Toggle");
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            if (changedInTheIde) ide.SetAccess(ServiceGuid, "Everyone");
            if (!force && !changedInTheIde)
            {
                var left = RunOn(ide, "import");
                Assert.False(left.ContainsKey("refused"), Json.Pretty(left));
                Assert.True(ide.Has(ServiceGuid));
                return;
            }
            if (!force)
            {
                var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
                Assert.Contains("FB_Valve.Service.xml: deleted on disk, changed in the IDE", failure.Message);
                Assert.True(ide.Has(ServiceGuid));
                return;
            }
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(ide.Has(ServiceGuid));
            Assert.True(ide.Has(toggle));
            AssertInStep(ide);
        }

        // The disk deleted a POU and the file of the folder below it while the
        // IDE edited the POU: --force deletes the POU, which takes the folder
        // and its member along, and the dry run says so too.
        [Fact]
        public void ImportForceDeletesAPouTheIdeEditedWithTheFolderBelowItWhoseFileTheDiskDeleted()
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.Move(ide.GuidOf("M_Toggle"), ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.st"));
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            ide.Reply("objects.settext", new Dictionary<string, object> { { "guid", valve }, { "implementation", "; (* edited in the IDE *)" } });
            ide.Calls.Clear();
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.delete ", StringComparison.Ordinal));
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.delete ", StringComparison.Ordinal) && call.Contains(" guid=" + ServiceGuid + " ", StringComparison.Ordinal));
            Assert.False(ide.Has(valve));
            Assert.False(ide.Has(ServiceGuid));
            AssertInStep(ide);
        }

        // The dry run of import --force names what the import deletes, makes
        // again and overwrites as the import's answer then does: a folder only
        // the IDE has inside one below a POU whose file the disk deleted as
        // deleted with it, the folders below a POU the IDE deleted as made
        // again.  It lists none of them as only the IDE changed, which cts sync
        // would settle, tells no one to run the cts import --force it is, and
        // says a deletion its row names once.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ADryRunOfForceNamesWhatTheImportDeletesAndMakesAgainAsItsAnswerDoes(bool ideDeleted)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            const string oldGuid = "f0000000-0000-0000-0000-000000000002";
            if (ideDeleted)
            {
                ide.Move(ide.GuidOf("M_Toggle"), ide.AddFolder("Old", oldGuid, ide.AddFolder("Service", ServiceGuid, valve)));
                ExportFrom(ide);
                ide.Delete(ServiceGuid);
            }
            else
            {
                ide.AddFolder("Service", ServiceGuid, valve);
                ExportFrom(ide);
                File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
                ide.AddFolder("Old", oldGuid, ServiceGuid);
            }
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            var result = RunOn(ide, "import", "--force");
            foreach (var key in new[] { "created_objects", "deleted_objects", "overwritten_ide_changes" })
                Assert.Equal(Listed(result, key), Listed(dry, key));
            var lines = ImportCommand.Build(dry).Details;
            if (ideDeleted)
            {
                Assert.Contains("Old PLC_Stabur/Plc Logic/Application/FB_Valve.Service.Old.xml", Listed(dry, "created_objects"));
                Assert.Contains("would create Service PLC_Stabur/Plc Logic/Application/FB_Valve.Service.xml", lines);
            }
            else
            {
                Assert.Equal(new[] { "FB_Valve.Service", "FB_Valve.Service.Old" }, Listed(dry, "deleted_objects"));
                Assert.Contains("would delete FB_Valve.Service.Old in the IDE", lines);
                Assert.Contains("deleted FB_Valve.Service PLC_Stabur/Plc Logic/Application/FB_Valve.Service.xml", lines);
                Assert.DoesNotContain("would delete FB_Valve.Service in the IDE", lines);
            }
            Assert.Empty((System.Collections.IEnumerable)((IDictionary<string, object>)dry["objects"])["ide_changed"]);
            Assert.False(((IDictionary<string, object>)dry["summary"]).ContainsKey("ide_changed"), Json.Pretty(dry));
            Assert.DoesNotContain(lines, line => line.StartsWith("ide_changed ", StringComparison.Ordinal) || line.Contains("cts sync", StringComparison.Ordinal)
                || line.Contains("cts import --force", StringComparison.Ordinal));
            AssertInStep(ide);
        }

        // The IDE deleted the folders below a POU (Service, Old inside it) that
        // the disk changed or partly deleted: the disk's file of the outer
        // folder edited, or gone with only the inner one's left.  The dry run of
        // import --force names under created_objects each folder the import
        // makes again, as its answer then does, and its text says each once.
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ADryRunOfForceNamesTheFoldersBelowAPouTheIdeDeletedThatTheDiskChangedOrPartlyDeleted(bool outerEdited)
        {
            var ide = FixtureIde();
            const string oldGuid = "f0000000-0000-0000-0000-000000000002";
            ide.Move(ide.GuidOf("M_Toggle"), ide.AddFolder("Old", oldGuid, ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"))));
            ExportFrom(ide);
            ide.Delete(ServiceGuid);
            var outer = Path.Combine(ValveDirectory, "FB_Valve.Service.xml");
            if (outerEdited) File.WriteAllText(outer, File.ReadAllText(outer) + "\n");
            else File.Delete(outer);
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            var result = RunOn(ide, "import", "--force");
            Assert.False(result.ContainsKey("partial"), Json.Pretty(result));
            Assert.True(ide.Has(oldGuid));
            foreach (var key in new[] { "created_objects", "deleted_objects", "overwritten_ide_changes" })
                Assert.Equal(Listed(result, key), Listed(dry, key));
            const string application = "PLC_Stabur/Plc Logic/Application";
            Assert.Contains("Service " + application + "/FB_Valve.Service.xml", Listed(dry, "created_objects"));
            Assert.Contains("Old " + application + "/FB_Valve.Service.Old.xml", Listed(dry, "created_objects"));
            var lines = ImportCommand.Build(dry).Details;
            Assert.Equal(1, lines.Count(line => line.Contains(" Service ", StringComparison.Ordinal) || line.Contains(" FB_Valve.Service ", StringComparison.Ordinal)));
            Assert.Equal(1, lines.Count(line => line.Contains(" Old ", StringComparison.Ordinal) || line.Contains(" FB_Valve.Service.Old ", StringComparison.Ordinal)));
        }

        // With no sync base, objects only the IDE has kept as XML, a graphical
        // member and a folder below a POU, are deleted by import --force, and
        // its dry run names them under deleted_objects as the import's answer
        // then does, not as left to cts sync.
        [Fact]
        public void ADryRunOfForceWithoutASyncBaseNamesTheObjectsOnlyTheIdeHasThatTheImportDeletes()
        {
            var ide = FixtureIde();
            var toggle = ide.GuidOf("M_Toggle");
            ide.MakeGraphical(toggle);
            ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ExportFrom(ide);
            Git("update-ref -d refs/cts/base");
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.M_Toggle.xml"));
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var dry = RunOn(ide, "import", "--force", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.delete ", StringComparison.Ordinal));
            var result = RunOn(ide, "import", "--force");
            Assert.False(ide.Has(toggle));
            Assert.False(ide.Has(ServiceGuid));
            Assert.Equal(new[] { "FB_Valve.M_Toggle", "FB_Valve.Service" }, Listed(result, "deleted_objects"));
            Assert.Equal(Listed(result, "deleted_objects"), Listed(dry, "deleted_objects"));
            Assert.Empty((System.Collections.IEnumerable)((IDictionary<string, object>)dry["objects"])["ide_changed"]);
            var lines = ImportCommand.Build(dry).Details;
            Assert.Contains("would delete FB_Valve.M_Toggle in the IDE", lines);
            Assert.Contains("would delete FB_Valve.Service in the IDE", lines);
            Assert.DoesNotContain(lines, line => line.Contains("cts import --force", StringComparison.Ordinal));
        }

        // A dry run names what the import makes, deletes and overwrites under
        // the keys the import's answer then names them by, the same objects by
        // the same names and files, with --force and without: objects new on
        // disk (a method, a function in a new folder), the folders below a POU
        // the import makes, by their file or by a Folder pragma alone, and,
        // with --force, a member the IDE deleted.  Its text says each once: an
        // object a row names as added or deleted gets no second line.
        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void ADryRunNamesWhatTheImportMakesDeletesAndOverwritesAsItsAnswerDoesOnce(bool force, bool pragmaOnly)
        {
            var ide = FixtureIde();
            var branch = FixtureIde();
            ide.Delete(ide.GuidOf("M_Toggle"));
            ide.Delete(ide.GuidOf("F_Scale"));
            branch.Move(branch.GuidOf("M_Toggle"), branch.AddFolder("Service", ServiceGuid, branch.GuidOf("FB_Valve")));
            var app = branch.GuidOf("Application");
            branch.Move(branch.GuidOf("F_Scale"), branch.AddFolder("Math", "f0000000-0000-0000-0000-000000000003", app));
            ExportFrom(ide);
            CheckOut(branch);
            if (pragmaOnly) File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            File.Delete(Path.Combine(ValveDirectory, "E_BenchMode.st"));
            if (force)
            {
                ide.Delete(ide.GuidOf("A_Reset"));
                ide.Reply("objects.settext", new Dictionary<string, object> { { "guid", ide.GuidOf("FB_Motor") }, { "implementation", "; (* edited in the IDE *)" } });
                ide.Calls.Clear();
            }
            var flags = force ? new[] { "--force" } : new string[0];
            var dry = RunOn(ide, "import", flags.Append("--dry-run").ToArray());
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            var result = RunOn(ide, "import", flags);
            Assert.False(result.ContainsKey("partial"), Json.Pretty(result));
            foreach (var key in force ? new[] { "created_objects", "deleted_objects", "overwritten_ide_changes" } : new[] { "created_objects" })
                Assert.Equal(Listed(result, key), Listed(dry, key));
            const string application = "PLC_Stabur/Plc Logic/Application";
            Assert.Equal(new[] { "F_Scale " + application + "/Math/F_Scale.st", "M_Toggle " + application + "/FB_Valve.st", "Math " + application + "/Math",
                "Service " + application + "/FB_Valve.Service.xml" }.Concat(force ? new[] { "A_Reset " + application + "/FB_Valve.st" } : new string[0]).OrderBy(name => name, StringComparer.Ordinal),
                Listed(dry, "created_objects"));
            var lines = ImportCommand.Build(dry).Details;
            Assert.Contains("deleted E_BenchMode " + application + "/E_BenchMode.st", lines);
            Assert.Contains("added M_Toggle " + application + "/FB_Valve.st", lines);
            Assert.Equal(1, lines.Count(line => line.Contains(" E_BenchMode", StringComparison.Ordinal)));
            Assert.Equal(1, lines.Count(line => line.Contains(" M_Toggle ", StringComparison.Ordinal)));
            Assert.Equal(1, lines.Count(line => line.Contains(" F_Scale ", StringComparison.Ordinal)));
            Assert.Equal(1, lines.Count(line => line.Contains(" Math ", StringComparison.Ordinal)));
            Assert.Equal(1, lines.Count(line => line.Contains(" Service ", StringComparison.Ordinal) || line.Contains(" FB_Valve.Service ", StringComparison.Ordinal)));
            if (pragmaOnly) Assert.Contains("would create Service " + application + "/FB_Valve.Service.xml", lines);
            if (force) Assert.Contains("would create A_Reset " + application + "/FB_Valve.st", lines);
            AssertInStep(ide);
        }

        // The same without --force: the import and its dry run refuse alike,
        // saying the POU was deleted on disk and changed in the IDE and what
        // settles it, before anything changes.
        [Fact]
        public void ImportRefusesAPouTheDiskDeletedAndTheIdeEditedSayingWhatSettlesIt()
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.Move(ide.GuidOf("M_Toggle"), ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.st"));
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            ide.Reply("objects.settext", new Dictionary<string, object> { { "guid", valve }, { "implementation", "; (* edited in the IDE *)" } });
            ide.Calls.Clear();
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("FB_Valve: deleted on disk, changed in the IDE", failure.Message);
            Assert.Contains("cts import --force deletes it", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            Assert.True(ide.Has(valve));
        }

        // A dry run counts in its first line, as compare does, an object changed
        // on disk and in the IDE (both=1), and its row says so, where only an
        // ide_changed=0 stood beside the POU the IDE edited and the disk deleted.
        [Fact]
        public void ADryRunCountsAndNamesAPouChangedOnDiskAndInTheIdeAsCompareDoes()
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ExportFrom(ide);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.st"));
            ide.Reply("objects.settext", new Dictionary<string, object> { { "guid", valve }, { "implementation", "; (* edited in the IDE *)" } });
            var answer = ImportCommand.Build(RunOn(ide, "import", "--dry-run"));
            Assert.Contains(new KeyValuePair<string, object>("both", 1), answer.Pairs);
            Assert.Contains("modified FB_Valve PLC_Stabur/Plc Logic/Application/FB_Valve.st: changed in the IDE too", answer.Details);
        }

        // A file beside a POU's that does not parse, as the folder's file of one
        // below it or beside a folder file the disk deleted: the import and its
        // dry run refuse, naming the file, and change nothing.
        [Theory]
        [InlineData("FB_Valve.Service.xml", false)]
        [InlineData("FB_Valve.Broken.xml", true)]
        public void ImportRefusesAFileBesideAPouThatDoesNotParse(string broken, bool deleteAFolder)
        {
            var ide = FixtureIde();
            if (deleteAFolder) ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ExportFrom(ide);
            if (deleteAFolder) File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            File.WriteAllText(Path.Combine(ValveDirectory, broken), "<Single Name=\"MetaObject\"");
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Contains(broken + ": the xml does not parse", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
        }

        // The text puts a member with settings of its own (its access rights)
        // into a folder below its POU, or takes it out: its settings file goes
        // along, FB_Valve.M_Toggle.xml becoming FB_Valve.Service.M_Toggle.xml
        // as export names it there (an accessor's with its property's), so
        // compare finds nothing after.  The dry run names the move first.
        [Theory]
        [InlineData("METHOD M_Toggle", "M_Toggle", false)]
        [InlineData("METHOD M_Toggle", "M_Toggle", true)]
        [InlineData("PROPERTY P_Open", "Get", false)]
        public void ImportMovesTheSettingsFileOfAMemberTheTextPutsIntoAnotherFolderBelowItsPou(string declaration, string withRights, bool outOfIt)
        {
            var ide = FixtureIde();
            var member = declaration.Split(' ')[1];
            ide.SetAccess(ide.GuidOf(withRights), "Everyone");
            if (outOfIt) ide.Move(ide.GuidOf(member), ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            ExportFrom(ide);
            var names = string.Join(".", withRights == member ? new[] { member } : new[] { member, withRights });
            var inside = "FB_Valve.Service." + names + ".xml";
            var outside = "FB_Valve." + names + ".xml";
            var from = outOfIt ? inside : outside;
            var to = outOfIt ? outside : inside;
            Assert.True(File.Exists(Path.Combine(ValveDirectory, from)), from);
            var text = Path.Combine(ValveDirectory, "FB_Valve.st");
            const string pragma = "(* cds-text-sync: Folder=\"Service\" *)\n";
            File.WriteAllText(text, outOfIt ? File.ReadAllText(text).Replace(pragma, "") : File.ReadAllText(text).Replace(declaration, pragma + declaration));
            var dry = RunOn(ide, "import", "--dry-run");
            var move = Assert.Single(((System.Collections.IEnumerable)dry["moved_settings"]).Cast<IDictionary<string, object>>());
            Assert.Equal("PLC_Stabur/Plc Logic/Application/" + from, move["from"]);
            Assert.Equal("PLC_Stabur/Plc Logic/Application/" + to, move["to"]);
            Assert.Contains(ImportCommand.Build(dry).Details, line => line.Contains(from + " -> PLC_Stabur/Plc Logic/Application/" + to, StringComparison.Ordinal));
            Assert.True(File.Exists(Path.Combine(ValveDirectory, from)), from);
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(File.Exists(Path.Combine(ValveDirectory, from)), from);
            Assert.Contains(">Everyone<", File.ReadAllText(Path.Combine(ValveDirectory, to)));
            AssertInStep(ide);
        }

        // A property in a folder below its POU, its accessors below it: the text
        // takes the property out and the disk deleted the folder's file, so the
        // import and its dry run move the property out, its accessors with it,
        // and delete the folder, with --force as without.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportDeletesAFolderBelowAPouWhosePropertyTheTextTakesOut(bool force)
        {
            var ide = FixtureIde();
            var property = ide.GuidOf("P_Open");
            ide.Move(property, ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve")));
            ExportFrom(ide);
            var text = Path.Combine(ValveDirectory, "FB_Valve.st");
            File.WriteAllText(text, File.ReadAllText(text).Replace("(* cds-text-sync: Folder=\"Service\" *)\n", ""));
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var flags = force ? new[] { "--force" } : Array.Empty<string>();
            var dry = RunOn(ide, "import", flags.Append("--dry-run").ToArray());
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            var result = RunOn(ide, "import", flags);
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(ide.Has(ServiceGuid));
            Assert.True(ide.Has(property));
            Assert.True(ide.Has(ide.GuidOf("Get")));
            AssertInStep(ide);
        }

        // A POU the disk moved to another directory, the member out of the
        // folder below it whose file the disk deleted: the import moves the POU,
        // the member out, and deletes the folder, also when the POU's old
        // directory is gone.
        [Fact]
        public void ImportDeletesTheFolderBelowAPouTheDiskMovedToAnotherDirectory()
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            var toggle = ide.GuidOf("M_Toggle");
            ide.Move(valve, ide.AddFolder("Sub", "f0000000-0000-0000-0000-0000000000b1", ide.GuidOf("Application")));
            ide.Move(toggle, ide.AddFolder("Service", ServiceGuid, valve));
            ExportFrom(ide);
            var sub = Path.Combine(ValveDirectory, "Sub");
            File.WriteAllText(Path.Combine(ValveDirectory, "FB_Valve.st"), File.ReadAllText(Path.Combine(sub, "FB_Valve.st")).Replace("(* cds-text-sync: Folder=\"Service\" *)\n", ""));
            Directory.Delete(sub, true);
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.False(dry.ContainsKey("refused"), Json.Pretty(dry));
            var result = RunOn(ide, "import");
            Assert.False(result.ContainsKey("refused"), Json.Pretty(result));
            Assert.False(ide.Has(ServiceGuid));
            Assert.True(ide.Has(toggle));
            AssertInStep(ide);
        }

        // A POU the disk moved to another directory with the file of the inner
        // folder below it, the outer folder's file deleted: the inner folder
        // would go with the outer, so the import and its dry run refuse, naming
        // the file the disk keeps, with --force as without.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportRefusesToDeleteAFolderBelowAPouTheDiskMovedWithTheInnerFoldersFile(bool force)
        {
            var ide = FixtureIde();
            var service = ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            const string oldGuid = "f0000000-0000-0000-0000-000000000002";
            ide.AddFolder("Old", oldGuid, service);
            ExportFrom(ide);
            var other = Directory.CreateDirectory(Path.Combine(ValveDirectory, "Other")).FullName;
            foreach (var name in new[] { "FB_Valve.st", "FB_Valve.Service.Old.xml" }) File.Move(Path.Combine(ValveDirectory, name), Path.Combine(other, name));
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var flags = force ? new[] { "--force" } : Array.Empty<string>();
            var dry = RunOn(ide, "import", flags.Append("--dry-run").ToArray());
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import", flags));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("FB_Valve.Service.Old.xml", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            Assert.True(ide.Has(oldGuid));
        }

        // The disk deleted the file of a folder below a POU and brings a new
        // folder inside it (FB_Valve.Service.Old.xml): deleting the outer folder
        // would take the new one along, so the import and its dry run refuse,
        // naming its file, before anything changes.
        [Fact]
        public void ImportRefusesToDeleteAFolderBelowAPouTheDiskAddsAFolderInto()
        {
            var ide = FixtureIde();
            ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ExportFrom(ide);
            var branch = FixtureIde();
            branch.AddFolder("Old", "f0000000-0000-0000-0000-000000000002", branch.AddFolder("Service", ServiceGuid, branch.GuidOf("FB_Valve")));
            CheckOut(branch);
            File.Delete(Path.Combine(ValveDirectory, "FB_Valve.Service.xml"));
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("FB_Valve.Service.Old.xml", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            Assert.True(ide.Has(ServiceGuid));
        }

        // A folder's file whose name puts it inside the folder below a POU
        // (FB_Valve.Service.New.xml) while the node above it it holds is the
        // POU's: as for a native file whose object is named otherwise than
        // the file, the import and its dry run refuse, naming the file and the
        // one export would write, before anything changes, so no folder gets
        // two files.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportRefusesAFolderFileBelowAPouWhoseNamePutsItElsewhereThanItsContent(bool serviceFileDeleted)
        {
            var ide = FixtureIde();
            ide.AddFolder("Service", ServiceGuid, ide.GuidOf("FB_Valve"));
            ExportFrom(ide);
            var service = Path.Combine(ValveDirectory, "FB_Valve.Service.xml");
            var text = File.ReadAllText(service);
            Assert.Contains(">" + ide.GuidOf("FB_Valve") + "<", text);
            File.WriteAllText(Path.Combine(ValveDirectory, "FB_Valve.Service.New.xml"),
                text.Replace(ServiceGuid, "f0000000-0000-0000-0000-000000000002").Replace(">Service<", ">New<"));
            if (serviceFileDeleted) File.Delete(service);
            var dry = RunOn(ide, "import", "--dry-run");
            Assert.True(dry.ContainsKey("refused"), Json.Pretty(dry));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import"));
            Assert.Equal(dry["refused"], failure.Message);
            Assert.Contains("FB_Valve.Service.New.xml", failure.Message);
            Assert.Contains("FB_Valve.New.xml", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => new[] { "objects.create ", "objects.move ", "objects.delete ", "objects.settext " }.Any(call.StartsWith));
            Assert.True(ide.Has(ServiceGuid));
            Assert.False(File.Exists(Path.Combine(ValveDirectory, "FB_Valve.New.xml")));
        }

        // The disk emptied a POU's body, its implementation marker deleted with
        // the lines, as export writes an empty body: the import empties the
        // IDE's body, with --force as without, all of it applied; export then
        // writes the file as it is and a second import has nothing to write.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ImportEmptiesTheBodyOfAPouWhoseFileHasNoImplementationMarker(bool force)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.Reply("objects.settext", new Dictionary<string, object> { { "guid", valve }, { "implementation", "xOpen := xOpen;" } });
            ExportFrom(ide);
            var file = Path.Combine(ValveDirectory, "FB_Valve.st");
            var exported = File.ReadAllText(file);
            Assert.Contains("END_VAR\n" + StPragma.ImplementationMarker + "\nxOpen := xOpen;\nEND_FUNCTION_BLOCK", exported);
            var emptied = exported.Replace(StPragma.ImplementationMarker + "\nxOpen := xOpen;\n", "");
            File.WriteAllText(file, emptied);
            var result = force ? RunOn(ide, "import", "--force") : RunOn(ide, "import");
            Assert.False(result.ContainsKey("partial"), Json.Pretty(result));
            Assert.Empty(((System.Collections.IEnumerable)result["unapplied_objects"]).Cast<object>());
            Assert.Equal("", Body(ide, valve));
            AssertInStep(ide);
            ExportFrom(ide);
            Assert.Equal(emptied, File.ReadAllText(file));
            RunOn(ide, "import");
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.settext ", StringComparison.Ordinal));
        }

        // A POU's body whose marker line the disk misspelled, commented out or
        // deleted is no empty body: the import and its dry run refuse the file,
        // naming its line, and the IDE keeps its body, with --force as without.
        [Theory]
        [InlineData("// --- Implementation ---\n", false)]
        [InlineData("(* // --- implementation --- *)\n", false)]
        [InlineData("", false)]
        [InlineData("", true)]
        public void ImportRefusesAPouWhoseBodyHasLostItsImplementationMarker(string marker, bool force)
        {
            var ide = FixtureIde();
            var valve = ide.GuidOf("FB_Valve");
            ide.Reply("objects.settext", new Dictionary<string, object> { { "guid", valve }, { "implementation", "xOpen := xOpen;" } });
            ExportFrom(ide);
            var file = Path.Combine(ValveDirectory, "FB_Valve.st");
            File.WriteAllText(file, File.ReadAllText(file).Replace(StPragma.ImplementationMarker + "\n", marker));
            var flags = force ? new[] { "--force" } : new string[0];
            var dry = RunOn(ide, "import", flags.Append("--dry-run").ToArray());
            Assert.Contains("FB_Valve.st: ", Convert.ToString(dry["refused"]));
            Assert.Contains(StPragma.ImplementationMarker, Convert.ToString(dry["refused"]));
            var failure = Assert.Throws<CliFailure>(() => RunOn(ide, "import", flags));
            Assert.Contains("FB_Valve.st: ", failure.Message);
            Assert.DoesNotContain(ide.Calls, call => call.StartsWith("objects.settext ", StringComparison.Ordinal));
            Assert.Equal("xOpen := xOpen;", Body(ide, valve));
        }

        static string Body(SnapshotIde ide, string guid) => Convert.ToString(((IDictionary<string, object>)((IEnumerable<object>)ide.Reply("objects.texts",
            new Dictionary<string, object> { { "guids", new object[] { guid } } })["objects"]).Single())["implementation"]);

        string ValveDirectory => Path.Combine(ViewFolder.Of(_root), "PLC_Stabur", "Plc Logic", "Application");

        static SnapshotIde FixtureIde() => new SnapshotIde(Path.Combine(Fixture, "snapshot.xml"));

        // The disk and the sync base become *ide*'s export, as after cts export.
        void ExportFrom(SnapshotIde ide)
        {
            File.Delete(StampPath());
            Export(ide.Reply);
            ide.Calls.Clear();
        }

        // The disk becomes *branch*'s export, as a checkout of a branch brings it;
        // the sync base and what cts keeps beside it stay the last export's.
        void CheckOut(SnapshotIde branch)
        {
            var kept = GitRepository.Run(_root, "rev-parse refs/cts/base").Trim();
            var state = Path.GetDirectoryName(StampPath());
            var files = Directory.GetFiles(state).ToDictionary(path => path, File.ReadAllBytes);
            ExportFrom(branch);
            Git("update-ref refs/cts/base " + kept);
            foreach (var path in Directory.GetFiles(state).Where(path => !files.ContainsKey(path))) File.Delete(path);
            foreach (var file in files) File.WriteAllBytes(file.Key, file.Value);
        }

        // *command* against *ide*, which changed since cts last read it.
        IDictionary<string, object> RunOn(SnapshotIde ide, string command, params string[] flags) =>
            ImportCommand.Execute(Call(command, flags, ide.Reply, false, null, "session:" + Guid.NewGuid().ToString("N")));

        // *command* against *ide* as the last export left it: the IDE's stamp
        // matches, so cts reads the IDE's files from the sync base.
        IDictionary<string, object> RunOnUnchanged(SnapshotIde ide, string command, params string[] flags) =>
            ImportCommand.Execute(Call(command, flags, ide.Reply, false, null, null));

        // Disk and IDE hold the same project, and the sync base holds the disk's
        // files of the POUs in Application.
        void AssertInStep(SnapshotIde ide)
        {
            var compared = CompareCommand.Execute(Call("compare", null, ide.Reply, false, null, "session:" + Guid.NewGuid().ToString("N")));
            var objects = (IDictionary<string, object>)compared["objects"];
            Assert.True(objects.Values.All(list => !((System.Collections.IEnumerable)list).Cast<object>().Any()), Json.Pretty(compared));
            var view = ExportCommand.Relative(_root, ValveDirectory);
            var disk = Directory.GetFiles(ValveDirectory).Select(Path.GetFileName).Where(name => name.StartsWith("FB_", StringComparison.Ordinal)).OrderBy(name => name, StringComparer.Ordinal).ToList();
            var held = GitRepository.Run(_root, "ls-tree --name-only refs/cts/base " + ProcessArgs.Quote(view + "/"))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(path => path.Substring(path.LastIndexOf('/') + 1))
                .Where(name => name.StartsWith("FB_", StringComparison.Ordinal)).OrderBy(name => name, StringComparer.Ordinal).ToList();
            Assert.Equal(disk, held);
            foreach (var name in disk)
                Assert.Equal(File.ReadAllText(Path.Combine(ValveDirectory, name)), GitRepository.Run(_root, "show " + ProcessArgs.Quote("refs/cts/base:" + view + "/" + name)));
        }

        // The IDE as one project: project.tree, project.export and the calls that
        // change objects read and write one snapshot, so tree and export agree.
        // As in CODESYS a folder is a node of the structured view only: its
        // object has no parent, and an object in it keeps its container as
        // parent; the tree is the view's.  An object made again is the one
        // deleted with that name.
        sealed class SnapshotIde
        {
            readonly XDocument _snapshot;
            readonly Dictionary<string, XElement> _deleted = new Dictionary<string, XElement>(StringComparer.Ordinal);
            int _made;
            internal readonly List<string> Calls = new List<string>();

            internal SnapshotIde(string snapshot)
            {
                _snapshot = XDocument.Load(snapshot, LoadOptions.PreserveWhitespace);
            }

            // Each structured view (the POU pool, the devices) has its list of entries.
            IEnumerable<XElement> Entries => _snapshot.Descendants("List2").Where(list => (string)list.Attribute("Name") == "EntryList").SelectMany(list => list.Elements("Single"));

            static XElement Field(XElement parent, string name) => parent?.Elements().FirstOrDefault(element => (string)element.Attribute("Name") == name);

            static string Meta(XElement entry, string name) => (Field(Field(entry, "MetaObject"), name)?.Value ?? "").Trim().Trim('{', '}');

            XElement Entry(string guid) => Entries.FirstOrDefault(entry => string.Equals(Meta(entry, "Guid"), guid, StringComparison.OrdinalIgnoreCase));

            static string ViewParent(XElement entry) => Field(entry, "ParentSVNodeGuid").Value.Trim();

            IEnumerable<XElement> Below(string guid) => Entries.Where(entry => string.Equals(ViewParent(entry), guid, StringComparison.OrdinalIgnoreCase)).ToList();

            static bool IsFolder(XElement entry) => Meta(entry, "TypeGuid") == ObjectKinds.FolderType;

            // The object an object below *viewParent* has as parent: the first above it that is no folder.
            string Container(string viewParent)
            {
                var entry = Entry(viewParent);
                return IsFolder(entry) ? Container(ViewParent(entry)) : viewParent;
            }

            internal string GuidOf(string name) => Meta(Entries.Single(entry => Meta(entry, "Name") == name), "Guid");

            internal bool Has(string guid) => Entry(guid) != null;

            // The node the object *guid* is below in the IDE's tree: its POU's, or a folder's.
            internal string ViewParentOf(string guid) => ViewParent(Entry(guid));

            // A member whose implementation is no text, as a graphical one's is.
            internal void MakeGraphical(string guid) => Blob(Entry(guid), "Implementation").Attribute("Name").Value = "Networks";

            internal void SetAccess(string guid, string group) => ImportCommandTests.SetAccess(Entry(guid), group);

            internal string AddFolder(string name, string guid, string parentGuid)
            {
                Entry(parentGuid).Parent.Add(new XElement("Single", new XAttribute("Type", "{6198ad31-4b98-445c-927f-3258a0e82fe3}"), new XAttribute("Method", "IArchivable"),
                    new XElement("Single", new XAttribute("Name", "IsRoot"), new XAttribute("Type", "bool"), "False"),
                    new XElement("Single", new XAttribute("Name", "MetaObject"), new XAttribute("Type", "{81297157-7ec9-45ce-845e-84cab2b88ade}"), new XAttribute("Method", "IArchivable"),
                        new XElement("Single", new XAttribute("Name", "Guid"), new XAttribute("Type", "System.Guid"), guid),
                        new XElement("Single", new XAttribute("Name", "ParentGuid"), new XAttribute("Type", "System.Guid"), Guid.Empty),
                        new XElement("Single", new XAttribute("Name", "Name"), new XAttribute("Type", "string"), name),
                        new XElement("Dictionary", new XAttribute("Type", "{2c41fa04-1834-41c1-816e-303c7aa2c05b}"), new XAttribute("Name", "Properties")),
                        new XElement("Single", new XAttribute("Name", "TypeGuid"), new XAttribute("Type", "System.Guid"), ObjectKinds.FolderType),
                        new XElement("Null", new XAttribute("Name", "EmbeddedTypeGuids")),
                        new XElement("Single", new XAttribute("Name", "Timestamp"), new XAttribute("Type", "long"), "1")),
                    new XElement("Single", new XAttribute("Name", "Object"), new XAttribute("Type", "{" + ObjectKinds.FolderType + "}"), new XAttribute("Method", "IArchivable")),
                    new XElement("Single", new XAttribute("Name", "ParentSVNodeGuid"), new XAttribute("Type", "System.Guid"), parentGuid),
                    new XElement("Array", new XAttribute("Name", "Path"), new XAttribute("Type", "string")),
                    new XElement("Single", new XAttribute("Name", "Index"), new XAttribute("Type", "int"), "-1")));
                Place(Entry(guid));
                return guid;
            }

            internal void Move(string guid, string parentGuid)
            {
                var entry = Entry(guid);
                if (!IsFolder(entry)) Field(Field(entry, "MetaObject"), "ParentGuid").Value = Container(parentGuid);
                Field(entry, "ParentSVNodeGuid").Value = parentGuid;
                Place(entry);
            }

            // CODESYS renames the POU in its declaration too.
            internal void Rename(string guid, string name)
            {
                var entry = Entry(guid);
                var old = Meta(entry, "Name");
                Field(Field(entry, "MetaObject"), "Name").Value = name;
                var declaration = Blob(entry, "Interface");
                if (declaration != null) declaration.Value = declaration.Value.Replace(" " + old, " " + name);
                foreach (var child in Below(guid)) Place(child);
            }

            internal void Delete(string guid)
            {
                var entry = Entry(guid) ?? throw new AgentException("unknown_object", "unknown object " + guid);
                foreach (var child in Below(guid)) Delete(Meta(child, "Guid"));
                _deleted[Meta(entry, "Name")] = entry;
                entry.Remove();
            }

            // The entry's path: its parent's, and the parent's name; the same for what is below it.
            void Place(XElement entry)
            {
                var parent = Entry(ViewParent(entry));
                Field(entry, "Path").ReplaceNodes(Field(parent, "Path").Elements().Select(element => element.Value).Append(Meta(parent, "Name"))
                    .Select(name => new XElement("Single", new XAttribute("Type", "string"), name)));
                foreach (var child in Below(Meta(entry, "Guid"))) Place(child);
            }

            static XElement Blob(XElement entry, string part) => entry.Descendants().FirstOrDefault(element => (string)element.Attribute("Name") == part)
                ?.Descendants().FirstOrDefault(element => (string)element.Attribute("Name") == "TextBlobForSerialisation");

            IDictionary<string, object> Node(XElement entry) => new Dictionary<string, object>
            {
                { "name", Meta(entry, "Name") }, { "guid", Meta(entry, "Guid") }, { "type", Meta(entry, "TypeGuid") },
                { "children", Below(Meta(entry, "Guid")).Select(Node).ToList() },
            };

            internal IDictionary<string, object> Reply(string method, IDictionary<string, object> args)
            {
                Calls.Add(method + " " + string.Concat(args.Where(pair => pair.Key != "declaration" && pair.Key != "implementation" && pair.Key != "xml")
                    .OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Key + "=" + pair.Value + " ")));
                var none = new Dictionary<string, object>();
                switch (method)
                {
                    case "project.tree":
                        var guids = new HashSet<string>(Entries.Select(entry => Meta(entry, "Guid")), StringComparer.OrdinalIgnoreCase);
                        return new Dictionary<string, object> { { "name", "demo" }, { "children", Entries.Where(entry => !guids.Contains(ViewParent(entry))).Select(Node).ToList() } };
                    case "project.export":
                        if (!args.TryGetValue("guids", out var wanted)) { _snapshot.Save(Convert.ToString(args["path"]), SaveOptions.DisableFormatting); return none; }
                        return SnapshotReply(args, ((IEnumerable<object>)wanted).Select(guid => Entry(Convert.ToString(guid))).Where(entry => entry != null).Select(entry => entry.ToString()).ToArray());
                    case "objects.create":
                        var name = Convert.ToString(args["name"]);
                        var given = args.TryGetValue("guid", out var own) ? Convert.ToString(own) : null;
                        var made = given != null && Entry(given) == null ? given : "f1000000-0000-0000-0000-0000000000" + (++_made).ToString("x2");
                        if (Equals(args["kind"], "folder")) AddFolder(name, made, Convert.ToString(args["parent_guid"]));
                        else
                        {
                            var again = new XElement(_deleted[name]);
                            Field(Field(again, "MetaObject"), "Guid").Value = made;
                            Entry(Convert.ToString(args["parent_guid"])).Parent.Add(again);
                            Move(made, Convert.ToString(args["parent_guid"]));
                            SetText(again, args);
                            // As the IDE does, a property comes with its accessors.
                            if (Equals(args["kind"], "property"))
                                return new Dictionary<string, object> { { "guid", made }, { "accessors", new[] { "Get", "Set" }.Where(_deleted.ContainsKey).Select(accessor =>
                                {
                                    var part = new XElement(_deleted[accessor]);
                                    var partGuid = "f1000000-0000-0000-0000-0000000000" + (++_made).ToString("x2");
                                    Field(Field(part, "MetaObject"), "Guid").Value = partGuid;
                                    again.Parent.Add(part);
                                    Move(partGuid, made);
                                    return (object)new Dictionary<string, object> { { "name", accessor }, { "guid", partGuid } };
                                }).ToList() } };
                        }
                        return new Dictionary<string, object> { { "guid", made } };
                    case "objects.import":
                        var xml = Convert.ToString(args["xml"]);
                        var imported = new XElement(_deleted[System.Text.RegularExpressions.Regex.Match(xml, "<Single Name=\"Name\" Type=\"string\">([^<]*)</Single>").Groups[1].Value]);
                        var importedGuid = "f1000000-0000-0000-0000-0000000000" + (++_made).ToString("x2");
                        Field(Field(imported, "MetaObject"), "Guid").Value = importedGuid;
                        Entry(Convert.ToString(args["parent_guid"])).Parent.Add(imported);
                        Move(importedGuid, Convert.ToString(args["parent_guid"]));
                        return new Dictionary<string, object> { { "guid", importedGuid }, { "parent_guid", args["parent_guid"] } };
                    case "objects.export":
                        return new Dictionary<string, object> { { "objects", ((IEnumerable<object>)args["guids"]).Select(Convert.ToString).Select(guid => new XDocument(new XElement(Entry(guid))))
                            .Select(entry => (object)new Dictionary<string, object> { { "guid", Meta(entry.Root, "Guid") }, { "meta", AgentExportMember.Of(entry, "MetaObject") }, { "object", AgentExportMember.Of(entry, "Object") } }).ToList() } };
                    // As the IDE does: the object stays where it is, whatever parent its file names.
                    case "objects.replace": Entry(Convert.ToString(args["guid"])); return none;
                    case "objects.move": Move(Convert.ToString(args["guid"]), Convert.ToString(args["parent_guid"])); return none;
                    case "objects.rename": Rename(Convert.ToString(args["guid"]), Convert.ToString(args["name"])); return none;
                    case "objects.delete": Delete(Convert.ToString(args["guid"])); return none;
                    case "objects.settext": SetText(Entry(Convert.ToString(args["guid"])), args); return none;
                    case "objects.texts":
                        return new Dictionary<string, object> { { "objects", ((IEnumerable<object>)args["guids"]).Select(Convert.ToString).Select(guid => (object)new Dictionary<string, object>
                            { { "guid", guid }, { "declaration", Blob(Entry(guid), "Interface")?.Value }, { "implementation", Blob(Entry(guid), "Implementation")?.Value } }).ToList() } };
                    case "project.save": return none;
                    // No IDE cache: each compare reads the whole export.
                    case "project.skeleton": throw new AgentException("unknown_method", "unknown method");
                }
                throw new InvalidOperationException("unexpected agent call " + method);
            }

            static void SetText(XElement entry, IDictionary<string, object> args)
            {
                foreach (var part in new[] { ("declaration", "Interface"), ("implementation", "Implementation") })
                    if (args.TryGetValue(part.Item1, out var text) && Blob(entry, part.Item2) is XElement blob) blob.Value = Convert.ToString(text);
            }
        }
    }
}
