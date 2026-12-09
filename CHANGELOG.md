# Changelog

All notable changes to this project will be documented in this file.

---

### Version 4.1.7 (2026-12-09)

_What changes against 4.1.6. Run the installer line again. Two fixes: `cts import` with the folders below a POU kept as XML (a ladder one), and `cts build --app` / `cts test --app` in a project where two devices each have an application of one name. The JSON of `cts build --app` names applications with their device now (`previous_application`: `Device/Application`, not `Application`), and gains `activated`._

**Import**

- `cts import` handles the folders below a POU kept as XML (a ladder one, `FB.xml` beside `FB.Service.xml`) and the members kept as XML in a folder below their POU (`FB.Service.M_Cfc.xml`) as it does those of a POU in ST (#80). `cts import --force` makes such a member the IDE deleted again in its folder, the POU and the folder first, where it refused the added file as not named as its object; a property in such a folder comes back with its accessors (`FB.Service.P_Open.Get.xml` goes below its property, which the import makes first), and an empty folder below such a POU too, whether the IDE deleted it alone or with its POU.

- A member's file renamed for another folder below its POU (`FB.M_Cfc.xml` to `FB.Service.M_Cfc.xml`, or out of one, or into an inner folder) moves the IDE's object there, where a replace from the file left it where it was; the import makes the folder it goes into and deletes one the disk deleted once the member is out.

- A folder below a POU that a branch renamed or moved (its file of the same guid, `FB_Valve.Service.xml` now `FB_Valve.Tools.xml`) is renamed or moved in the IDE, where the import made a second folder and left the old one empty; its dry run names no folder made.

- An empty folder below a POU kept as XML whose file the disk deleted goes in the IDE too.

**Several applications**

- `cts build --app` and `cts test --app` take an application with its device before its name (`Device_1/Application`), as their refusals name it, where they took only its name and refused the name they had listed (#81). The name alone still works where only one device has it; a name two devices have is refused with the applications it names and the device form to pick one (`Next: cts build --app Device/Application`). The line `cts build --app` prints on the switch names both applications with their devices (`Device_1/Application is the active application now, instead of Device/Application`).

### Version 4.1.6 (2026-12-03)

_What changes against 4.1.5. Run the installer line again. Mostly fixes: `cts import` with folders below a POU, the task rules of `cts analyze` and `cts diagram tasks --moves`. CTS0102 and CTS0103 now also look at programs' variables, so `cts analyze` may name a few new findings the first time._

**Import**

- `cts import` sets the settings of a member in a folder below its POU (`FB_Pump.Service.M_Start.xml`, an accessor's `FB_Pump.Service.P_Speed.Get.xml`, a folder name with a dot) and of a member of a POU renamed on disk; a settings file removed with its text leaves the sync base, and when the IDE changed those settings the object is deleted only with `--force`; `--take ide` on the settings of an object the IDE deleted removes the file instead of failing; and a build flag the text says keeps its value when the IDE object has no build property or the settings file lacks the flag. A build field the file adds no longer leaves the settings unapplied because the IDE stores the fields in its own order, settings the IDE gave an object whose text the disk deleted also stop the delete without `--force`, `--take ide` writes the settings of an object the IDE has without a timestamp, the file of a folder below a POU named like one of its members (`FB_Valve.Service.M_Toggle.xml`) is no longer taken for that member's settings, compiler defines the settings file changes from a value the pragma cannot hold go to the IDE, and a field of its object in a renamed POU's member's file is named as not taken.

- An import names the file of a folder it makes below a POU after the POU's own file, also for a member still in a file of its own (`FB_Valve.M_Toggle.st`). A branch that brings such folders with their files (`FB_Valve.Service.xml`, `FB_Valve.Service.Old.xml`) gets each folder the IDE lacks made below its POU, a new POU first, with the guid its file names; the disk and the sync base keep the branch's files instead of gaining `FB_Valve/Service/.cds-object.xml`, and no folder named `FB_Valve.Service.Old` appears beside the POU.

- Such a folder is made with the name its file holds (`v1.0`, `A:B` in `FB_Valve.A_B.xml`), once, not one folder per dot or one named as the file; a folder beside a POU whose name starts with the POU's (`FB_Valve.Backup`) is made beside it, not below it. One the IDE already has under another guid, or below a POU renamed on disk, no longer refuses the import or stays out of the sync base: its file takes the IDE's. `cts import --force` makes such a folder the IDE deleted again, the member back inside, and an empty one too, whether the IDE deleted it alone or with its POU, where it was refused as an object named otherwise than its file (#80); `--save` saves when only such a folder was made, which `created_objects` names; and a dry run refuses a folder below a POU the IDE deleted as the import does. Such a folder whose file the disk deleted is deleted in the IDE too, as a top-level folder is, after the members the text takes out of it and never with one; while the `Folder` pragma of a member still names it, or it holds a member the disk does not have, the import refuses and says which. A member its `Folder` pragma puts into another folder below its POU, or out of one, takes its settings file along (`FB_Valve.M_Toggle.xml` becomes `FB_Valve.Service.M_Toggle.xml`, a property's accessors' too), which a dry run names; access rights copied from another kind of object, whose right ids the IDE replaces with its own kind's, are named unapplied with the ids it replaced; and `created_objects` gives the accessors a recreated property brings their file too. Deleting such a folder also works when the IDE is unchanged since the last export, below a POU renamed on disk, and with a graphical member whose file the disk deleted with it; the disk deleting a POU the IDE edited takes the folder along under `--force` instead of failing; `--force` deletes such a folder only the IDE has, or one it changed; a folder only the IDE has inside it, or a member the IDE moved into it, refuses the import and its dry run alike instead of going along or failing part way; and a file beside a POU that does not parse is refused by name instead of stopping the import. It also deletes a folder that held a property the text takes out, which its accessors no longer refuse, under `--force` too; deletes a graphical member whose file the disk deleted in such a folder when the IDE is unchanged since the last export, where the member stayed or the folder was refused; and finds the folders inside it where the disk moved the POU, so a POU moved to another directory no longer stops the import with a missing directory, and a folder whose file moved with the POU is not deleted with the outer one under `--force`; a new folder the disk brings inside one whose file it deleted refuses the import and its dry run, where the import made it and then deleted both. A POU the disk deleted and the IDE edited is refused saying so and that putting its file back keeps it or `--force` deletes it, not "cannot identify disk text", and the text answer of an import names why each object stayed unapplied (the right ids the IDE replaced), not only `--json`. A dry run with `--force` names what the import overwrites, deletes and makes again, in its text and under the keys the import's answer uses (`overwritten_ide_changes`, `deleted_objects`, `created_objects`): a folder only the IDE has inside one deleted below a POU goes with it, a property the IDE deleted comes back with its accessors, where it listed them as changes only the IDE made that `cts sync` would settle and said to run the `cts import --force` it was; with `--force` and without, its `created_objects` now names every object the import's answer then names, objects new on disk and the folders made for them (one the disk has only as a directory, one below a POU a member's `Folder` pragma alone names) too, and its text says each once: no `would delete` line beside the `deleted` row of the same object, and a `would create` line only for what no `added` row names. A dry run also counts an object changed on disk and in the IDE (`both=1`) and says so on its row, as compare does, where only `ide_changed=0` stood beside a POU the disk deleted and the IDE edited.

- `cts import` empties the body of a POU whose file has no `// --- implementation ---` line, as `cts export` writes an empty body; before, the IDE kept its body and the import ended unapplied, with `--force` too. Code after the declaration of a POU, method or accessor with no such line before it, or a line that reads like it and is not it (`// --- Implementation ---`, `// --- implementation --`, one inside a comment), makes the file not importable, naming its line, where the import put the body into the declaration and emptied the IDE's. `cts import --force --dry-run` without a sync base names under `deleted_objects` the objects kept as XML only the IDE has (a graphical member, a folder below a POU), which the import deletes, where it listed them as left to `cts sync`. Each unapplied object's text line says its own cause (the agent's error, else the parts the IDE read back otherwise) and the closing line no longer calls every miss a text the IDE did not read back. A folder's file below a POU whose name puts the folder elsewhere than its `ParentSVNodeGuid` (`FB_Valve.Service.New.xml` naming `FB_Valve` as its parent) is refused, naming the file export would write, where the import made the folder and wrote a second file beside it. The import names a folder below a POU it deleted by its file's name (`FB_Valve.Service`), as its dry run and `cts compare` do.

**Tasks: what two tasks share**

- CTS0102 and CTS0103 now cover a program's variables, not only GVLs: one written as `PRG_Main.nSpeed` from another task's code, or in the program's own code (where `nSpeed` alone names it, in its methods and actions too, unless one declares its own), counts for that task; a program's `VAR_TEMP` does not.

- A property used through an instance (`fbAxis.P_Speed := 5`, `n := fbAxis.P_Speed`), through `THIS^` or by its name in its block runs its `SET` or `GET` in the task of that code: what the accessor writes and reads counts there, through the instance's `VAR_IN_OUT` too. A property's use is also a reference for CTS0107, which names it as the property (`uses the property 'FB_Axis.P_Speed'`, not `calls 'FB_Axis.P_Speed.Get'`), and a call in the call graph.

- A method's own variable named like its block's `VAR_IN_OUT` is no longer taken for what the instance was given, a method the block's code calls on another instance of its type (`fbOther.Clear()`) no longer counts as one of its own, an instance inside a structure (`stLine.fbFill.Clear()`) reaches what it was given, and the inner instance of each of two instances of a block (`Fast.lineA.fbFill.Clear()`) reaches only what that one was given, not also what `lineB.fbFill` was.

- A property is followed through `THIS^.fbAxis.P`, through an instance the block inherits, through a GVL instance named bare (`fbAxis.P := 5`) and in a program whose file is named apart (`MAIN__1a2b3c4d`); assigning it runs its `SET` and writes no part of the instance, so CTS0102 no longer names `PRG_Main.fbAxis` for two tasks that set its property. A method's own instance hides its program's of that name, `Mode.Run` (a type named like a property of the block) no longer runs the property's `GET`, a method that hides its block's `VAR_IN_OUT` still reaches it through the methods it calls, `PRG_Main.fbFill.Clear()` takes the `PRG_Main` of the caller's application, and a program's method or accessor that another task calls is reported for that task instead of being left to CTS0104. `THIS^.nSpeed` in a program's method or accessor is the program's `nSpeed` as `nSpeed` is, even where the method declares its own. A variable handed through `THIS^` to another block's `VAR_IN_OUT` (`fbFill(aBuf := THIS^.aBuf)`, `fbFill.Put(aDst := THIS^.aBuf)`), in a program or a block, is bound as `aBuf` is, and `THIS^.aBuf` in a block's method where `aBuf` is the block's `VAR_IN_OUT` reaches what the caller bound, also in a method that declares its own `aBuf` or takes one as its own `VAR_IN_OUT` (where `aBuf` alone is the method's), so what the callee does to it counts for CTS0102 and CTS0103. Two applications that each have a `PLC_PRG` of their own no longer share what it calls: a task runs only its application's `PLC_PRG` and what that one calls, so the other's writes no longer make a hazard in it, a program of the POU pool another application runs too no longer hides the hazard of its method called from another task, and `cts analyze` no longer fails reading one's calls in the other's text. CTS0085 follows each one's calls apart too, so a call in one and a call back in the other make no recursion and a recursion only in the second application's copy is no longer missed; `cts diagram tasks --moves` lists a move of such a program once and moves a block only one program of the task calls whatever the other application's `PLC_PRG` calls, and `--move` refuses a function as it should where the other application has a block of its name. A GVL variable or instance named bare (`fbAxis.P := 5`, `nCount := 0`) is the one of the code's own application where another application declares the name too, and a program's method or accessor that a task which does not run the program calls is reported for that task also when two other tasks run the program. A POU named from one application is its own or the POU pool's, never another application's of that name, for the task rules, CTS0085 and `cts diagram folders`; a block, method or base block named there is that application's too, and an instance inside one application's program no longer takes what the other's program of that name gave it. An output mapped through `THIS^` (`fbTimer(Q => THIS^.xOut)`) is a write, and a derived block's `VAR_IN_OUT` it inherits is bound and followed into its methods as its own is, by `THIS^.aBuf` or `aBuf`.

**cts diagram tasks --moves**

- `cts diagram tasks --moves` warns of a move into a task of the same interval and a lower priority too: the code now waits for the tasks it held up. Of two moves warned of in different ways (one more urgent, the other less), neither leaves the other out any more.

- A program that code calls rather than a task's list runs in its caller's task, as a function does: `--moves` proposes the program or block that calls it instead, and `--move` refuses it.

- `fixes N` counts only the hazards `cts analyze` reports: one the baseline, a suppression, a `cts:ignore-file` directive or the configuration hides gets no move, and `adds N` leaves out a new hazard the configuration or a directive would hide, so such a move is no longer dropped. The same goes for the moves in `cts diagram view` and for `--moves` after `--move`, and now for `hazards=N` and the red of `cts diagram tasks` (with `--move` and `--since` too) and of every task drawing in `cts diagram view`; of two findings `cts analyze` tells apart only by number (one global or program two applications share from the POU pool), the one the baseline or a suppression holds is the one hidden.

- Among moves that fix as much, `--moves` and the view's Tasks tab put the one with the milder warning first: less urgent at the same pace, then more urgent, then a change of interval, the larger the graver (twice before 25 times), then another kind of task; warnings on one move add up, and a pace that is not an interval weighs more than any change of interval. The "draw one before and after" line names, of the shown moves, one that adds nothing if there is one, then the one with the mildest warning, one with none if there is one. A move between two tasks of the same kind at other paces says both (`runs on event bStop instead of on event bStart`), and moves the other way between two intervals rank alike.

**Several applications**

- Two applications that each have a program, block, GVL or task of one name get a card each in `cts docs` and a node or class each in `cts diagram calls`, `classes` and `view`, named with the application's folder (`PLC_PRG (Device/PLC Logic/App2)`) only where the name repeats: what one calls, runs in, reads and writes, and the base it extends (its application's, else the POU pool's), no longer lands on the other's card, a name two applications share asks `--from` for one of them, a task's name too where `--from MainTask` said no task is named so, and one only one of them runs programs under draws that one, and `GVL.x` in an application's code is its own GVL's, not the POU pool's list of that name. A child application's code (a task configuration of its own in a folder of its parent's) calls, reads, writes and extends its parent application's objects, its own of a name first, where its calls, globals and inherited members were lost in the docs, the drawings and the rules; CTS0070, CTS0051, CTS0059 and CTS0093 take a global named bare only from the code's own application (or its parent's, or the POU pool), so a local `nSpeed` no longer hides another application's global; and two lists of one application that give a name two types leave it open also in two folders, as folders do not scope names.

### Version 4.1.5 (2026-12-02)

_What changes against 4.1.4. Run the installer line again. `cts analyze` reports six new rules; a CI step that fails on `suspicious` may stop on them the first time: look at what they name, or keep the old state with `cts analyze baseline create`._

**Tasks: what two tasks share**

- New Concurrency rules read the task configuration and what each task reaches through its calls. CTS0102: a global two tasks write. CTS0103: a structure, array, string or union that one piece of code changes part by part (or whole) while code of another task reads several of those parts together, or copies it whole. CTS0104 (danger): a program two tasks run, or an FB instance two tasks call, whether a GVL declares it or a program (`PRG_Main.fbAxis()`, `PRG_Main.fbAxis.Stop()` from another task). Each finding names, per task, the code that makes the access.
- The rules look at the part of a variable each access reaches: tasks that write different fields of one structure share nothing, two `BIT` fields or two bits of one word are one write, the members of a union are one part, elements `a[1]`, `a[2]`, `a[1, 2]` and `a[-1]` are apart, and a read of one `INT` sees it whole. Tasks that all store the same value (`xReset := FALSE`, also written `0` or `16#0`) lose nothing and are not reported. Nor is a BOOL flag one task only sets and another only clears, each under a condition (a request and its acknowledgement), or a write made once under a start-up latch (`IF NOT xInit THEN ... xInit := TRUE; END_IF`); a number, a computed value, a task storing both values and a clear on every cycle still are, and start-up writes still count for CTS0106. CTS0103 leaves out a read whose value only reaches a display (copied, through pure functions at most, into a global no code reads) and BOOL flags each set or cleared on their own; it reports a union member read as a value wider than the pieces another member is written in. A write counts through an array index (`GVL.aAxis[i].nSpeed := ...`) and a block's output (`fb(Q => GVL.xDone)`), and a variable handed to a `VAR_IN_OUT` counts as what the callee does with it, through further calls and recursion: a write, a read, or nothing when it never touches it; a named argument (`fb(xEnable := TRUE)`), a field of a local and a variable of the method's own block are no global, and a local named like a program is not that program. An FB without variables keeps nothing between calls and is not reported by CTS0104.
- A block's method or action called through an instance (`PRG_Main.fbFill.Clear()`) runs in the task of that call: what it does to the variable the instance's `VAR_IN_OUT` was given (`fbFill(aBuf := GVL.aBuf)`) counts for that task, not for the task that calls the instance; one the block's own code calls counts where the instance is called.
- `cts diagram tasks` draws each task and each GVL that one task writes and another reads or writes: how many variables each task writes and reads, and each program two tasks run. `cts diagram tasks GVL` shows one GVL variable by variable, `cts diagram tasks TASK` what one task shares and with whom, and only the hazards it is in. A task interval written as a literal (`T#200MS`) reads `200 ms`.
- `cts diagram tasks --since REF` draws what a change fixed or added in one picture: what went away dotted and grey, what is new thick, `2 hazards → 0` on the counts.
- `cts diagram tasks --moves` lists which program or function block to run in which other task to take hazards away, with how many each fixes and adds and how often and how urgently it then runs (`runs every 2 ms instead of 50 ms, priority 1 instead of 10`). A function, method or action runs in its caller's task, so it moves through the program or block that calls it. A move into a task at least twice as fast or slow, of another kind, or more urgent is marked `[WARN]`; among moves that fix as much, the least change of rhythm comes first. `--move CODE=TASK` draws the project as it would be, before anything changes; a program whose block instance two tasks call is drawn as that program.
- `cts guide tasks`: the recipe from the hazards to a checked change.

**Structure: code and folders that are hard to follow**

- CTS0105 (style): a POU, method or action whose branches and loops, weighted by how deep they nest, pass a limit (100 by default) and that nests at least 4 deep (option `depth`): a long flat state machine or copies of one block are not reported. The message gives lines of code, END_ lines inside the body included; the rule's doc says how a CASE, its labels, its arms and every ELSE count.
- CTS0106 (style): a global, or a field of one, that four or more POUs assign; the finding names the part and the writers.
- CTS0107 (style): two folders of one application that use each other where one side does so in only a few places; one finding per object (a block with its methods) names the one move that unties the loop without tying other folders: the object into the folder it fits, a type into the folder that alone or most uses it, or into a folder of shared types, and which other loops the move unties too. Calls, globals, another program's variables and instances (`PRG_Main.nCount`), variable and field types, return types, `EXTENDS` and every `IMPLEMENTS` count as use; a program a task runs is where uses start.
- `cts diagram modules [FOLDER] [--since REF]` draws which folders use which, the loops between them in red, counting what CTS0107 counts and only what is built, and with `--since` the loops a change undid. With a folder, the folders that use its objects stand on the left and those it uses on the right.
- `cts guide structure`: how to read the picture and untangle folders.

**cts diagram view**

- The page has a Tasks tab (the tasks picture, each task and GVL, and the moves of `--moves` with each one drawn before and after) and a Folders tab (the folders picture and each folder's own). A click anywhere on a task, GVL or folder opens it; a click on a function in a folder opens its calls.

**Compare and import**

- An object without any text that one side lost (an interface property's `GET` / `END_GET`, an empty accessor or action) now counts as deleted. Before, deleting such a Get in the IDE left `cts import --force` at `text=0` and the IDE without it, and taking `GET` / `END_GET` out of a file to make a property read-only left the IDE's accessor in place (#78).
- A text object's settings `.xml` (beside its `.st`, or a member's `Owner.Member.xml`) no longer refuses `cts import` and `cts sync`. The MetaObject properties it holds otherwise than the IDE, its access rights among them, are set on the object after its text, through the new agent method `objects.setproperties` (deny key `sync_import_text`); a removed `.xml` takes them out of the object, and the object is named under `updated_settings`. `cts import --force` gives an object the IDE deleted its settings back when it makes it again, and the file takes the new GUID. The pragma keeps the build settings and folder it holds. A field of the object outside the text and the properties still refuses, naming the field and what to do; both sides changed is a conflict, as for another `.xml`. A member's `Owner.Member.xml` is no longer taken for an object of its own (#79).
- A folder below a POU that an import makes for a member's `Folder="..."` pragma gets its `Owner.Folder.xml` on disk, as `cts export` writes it, so `cts compare` after the import no longer lists it as changed in the IDE.

**Messages**

- A failed `cts analyze` says when the policy file, not the analysis, failed.
- A git command that fails without printing anything is named with its exit code.

### Version 4.1.4 (2026-11-29)

_What changes against 4.1.3. Run the installer line again. A repo with interface properties then shows them once as changed in the IDE, because the export now writes their `GET` and `SET`: run `cts sync` once to write them into the files._

**Import**

- `cts import --force` no longer deletes the device above a device the IDE deleted. It made the deleted device again and then deleted the device above it, Plc Logic and applications included (#74).
- Block comments nest as CODESYS reads them: `(* a (* b *) c *)` is one comment for import, compare, `cts fmt` and `cts analyze`. A method with a nested comment above its header was not importable ("expected a member header"). A comment nothing closes names its line (#75).
- A `GET` or `SET` added in the file to a property the IDE has is created; before, compare listed it as added and the import left it out without a word. A property created from a file that lists only `GET` (or only `SET`) gets only that accessor. An accessor's empty declaration is written, so a new Get or Set without a `VAR` block no longer shows as changed (#76, #77).
- `cts import --force` makes a property the IDE deleted again with the accessors its file lists, and an accessor the IDE deleted alone; before it refused with "cannot recreate object kind GET" (#77).

**Export and sync**

- An abstract method is exported into its POU's file as `METHOD ABSTRACT Name ... END_METHOD`, and the Get and Set of an abstract or an interface property as `GET` / `END_GET`. Before, they were dropped from the export without a word. A member of a type cts does not know is kept beside its POU as `Owner.Member.xml` (#76).
- `cts sync` of a member the IDE added with a modifier in its header (`METHOD PRIVATE Run`, `PROPERTY PUBLIC P`) no longer stops with "cannot find exported METHOD block". A Get or Set the IDE added goes into its property, a `GET` before a `SET`; before it was written after the file's last block, where no import could read it (#76).
- Writing a body into a member that has none (an abstract method, an accessor of an abstract or interface property) names the object and says why.

**Commands**

- `cts new method|action|property` works in a project whose application folder has another name. A member needs no `--parent`, which now only picks among several `<POU>.st`.
- `cts read-object FB_Pump.Start` reads a member as `cts new` names it (`FB_Pump.Speed.Get` for an accessor).
- `cts new property I_X.P` writes the property with an empty `GET` and `SET`, as the export writes it.

---

### Version 4.1.3 (2026-11-25)

_What changes against 4.1.2. Nothing to do on upgrading: run the installer line again._

**Branch switches and import**

- A folder's file is `Name.xml` while the folder is empty and `Name/.cds-object.xml` while objects lie below it. A branch switch that empties or fills a folder now leaves the folder in the IDE and changes only the objects below it; before it deleted the folder (and `cts compare` then said the IDE deleted it), or deleted it and made it again.
- `cts import --force` makes an `.xml` object the IDE deleted again from its file, as its hint says; before it refused with "deleted in the IDE; cts sync removes the file".
- A folder an import makes again keeps the guid its file names, so the files below it no longer change after a branch switch. An empty folder's `Name.xml` is imported as a folder; before, one below a visualization stopped the import with "a new container; make it in the IDE".
- An import no longer rewrites a native file the IDE differs from only in its bookkeeping (a visualization's UniqueIdGenerator, which every import raises), so `cts project update` leaves nothing to commit after a branch switch.
- Objects the IDE makes along with another (a visualization manager's style image pool, a library manager made again with it) no longer leave an import partial.
- View files are replaced and deleted with a retry of about 3 s when another program holds them open (an antivirus, a search indexer, a git client), and the error names the file; before, `cts project update` after two quick branch switches stopped with `cause=internal`.

---

### Version 4.1.2 (2026-11-20)

_What changes against 4.1.0. Nothing to do on upgrading: run the installer line again._

**Import safety**

- An object the IDE changed or deleted since the last sync, which `cts import` leaves as the IDE has it, makes the run partial: exit 2 and `ide_left=N`, so `cts import && cts build && cts download` stops instead of downloading the IDE's code. The first lines name the objects and the way on (`cts compare`, `cts import --force`, `cts sync`). An object only the IDE has keeps the run ok; the quick window's footer says which it was.
- An object whose IDE text an earlier sync recorded is listed under `ide_older`: the IDE holds an older version, as after reopening a project file saved before the last import. When the folder changed it too, import no longer merges the two; before the merge took the last import's lines, which the IDE had lost, out of the folder file as well. Such an object stays as it is on both sides and the run is partial; `--dry-run` names it `ide-older`. Objects, text lists and `.xml` objects alike.
- `cts import --take KEY=disk|ide` settles an object whole, without a merge, and takes the object's name as the conflict line shows it (a text list's `.xml` and `.csv` are one object). A name objects in other places share is refused with their keys; a refused key lists the objects both sides changed.
- A text list both sides changed is merged row by row, found by TextID, so rows each side added (`cts visu from-svg` on disk, an id the IDE gave a text) go in together instead of a conflict at the end of the `.csv`. Only a cell both changed to other texts, or a row one side changed and the other removed, is a conflict.
- `cts import --force` gives the IDE the rows of a text list only the IDE changed, and an alarm group's messages; before it skipped the `.csv`, still answered `overwrote-ide`, and the next import found the IDE's empty list again.
- `cts import` names a placeholder the device and library profile do not know, with the `cts lib remove` and `cts lib add` that reference the library itself; `cts lib add --placeholder` says the name must be one they know.

**Online**

- `cts write` tells an accepted write from a refused one: `read_back=held` when the PLC showed the value, `read_back=reset` with `shown=` when the IDE accepted the write but the PLC showed another value on every read for 2 s (a request flag the program clears faster than the IDE's monitoring refreshes, or a variable overwritten every cycle), `read_back=unreadable` with the reason. All three exit 0; a refused write stays an error. `value` is the IDE's spelling of what was written (`written_as` is gone), and several pairs answer `held=N` and share one read-back. `cts trend on`/`off` and `cts snapshooter restore` read the same states. The guide shows how to check a request through what acknowledges it.
- `cts read` and `cts write` take a variable with its application in front, as IO mappings and watch lists write it (`Application.GVL.x`, `Device.Application.GVL.x`); a GVL or program named like the application keeps its variable. `cts read` expands such a structure.
- `cts download` and `cts connect` wait for the IDE's outcome up to 10 minutes instead of 120 s, and download once: a login that already downloaded is not followed by a second download.
- A `cts connect` that the PLC's other application refuses ends in `Next: cts download`, the command that logs in and replaces it.
- `cts status` names the logged-in application's state, `app=run`, `stop` or `exception`, from the runtime's operating flags; the exception line points at `cts plc-log`.

**Visualization**

- `cts visu from-svg` gives a textfield or plain shape with `data-cds-input` (`numpad`, `keypad`, `edit`, `default`) the IDE's Write Variable input on the variable it shows, with `data-input-min`/`-max` as its limits; `visu to-svg` writes it back and `visu bind --input` sets it.
- `numpad` and `keypad` are the dialogs the application's Visualization Manager names (`VisuDialogs.NumPad2`/`Keypad2` under a 4.x VisuDialogs), the only ones CODESYS instantiates; with no manager on disk they are refused, pointing at `default`. `visu from-svg` and `visu check` report an input dialog the manager does not name, and a Library Manager without VisuDialogs with the `cts lib add` that references it.
- `cts visu settings` shows and sets the start screen (`--start-visu`), isotropic scaling (`--isotropic`) and CurrentVisuGlobal (`--current-visu`) of an application's visualization; the IDE leaves CurrentVisuGlobal off, so screen switching from code did nothing. It and `visu check` report a start screen naming no screen and code writing CurrentVisu while CurrentVisuGlobal is off. `visu create-screen` loses `--start-visu`: the clients' start screen is the manager's, not the screen's.
- A combobox takes `data-list-rows` and `data-row-height`; left out, the style decides as before. `visu to-svg` writes them back and `visu lint` reports an explicit list that fits neither below nor above the combobox. The combobox template carries the dropdown members most exported comboboxes have; before it carried one screen's values for a 52 px element, which gave a lower combobox huge rows.
- Elements carry an explicit font, so WebVisu shows the sketch's typeface and size instead of the style's Font-Standard. Labels and text fields get their rotation centre, and `visu check` no longer asks for a centre at X+W/2, which the IDE itself does not keep.
- In a project without a GlobalTextList, `visu from-svg` writes `POUs/GlobalTextList.xml` and `.csv` for `cts import` to create; before every text got the id 1.
- A new screen takes its place in the project tree from the `.cds-object.xml` of its folder and the ones above, so `--create-screen` accepts a folder that holds only `.st` files and refuses one the IDE does not have yet.
- `visu lint`'s type scale is 11/12/16/22/28/36/48, 36 and 48 for a value card's number; `--fix` moves 13, 15, 17, 20 and 24 to the nearest step. Three or more crowding pairs at one gap are one line, so a dense table is not thirty, and a box 4 off a multiple of 8 centred on the grid counts as on the grid.

**Commands**

- `cts lib add` and `lib redirect` edit the application's Library Manager when the project has one application beside the root's; with several the refusal gives the `--app` command, and outside a sync folder it points at `cts status`.
- `cts project update` on a colleague's PC keeps the reason a pull did not go through instead of "no upstream".
- `projects.json` is refused, not written over, when it cannot be read, and is replaced atomically.
- `cts new` refuses a member name the owner has as a member or a variable, not one it merely mentions.
- `cts docs` puts the previous bundle back after a copy that stopped half way.
- `visu lint --fix` re-reads with the view the sketch was read with and writes no pass whose fixes leave no sketch.
- The problem report hides a path with spaces whole and keeps a placeholder an object is named like.
- The FSM window's Live read recovers from any failure.

**Agent**

- The dialog watcher reads button captions from the window's own text with a deadline, never from the dialog's thread.
- A PLC file run's own failure is no longer hidden by giving the shared connection back; reading the project's trace answers `plc_error` when the deny list keeps cts off the PLC's files.

**Install and documentation**

- Each release carries `cds-text-sync-<tag>.zip` and its `.sha256`, which the installer downloads first, so a release install no longer fetches the agent binaries from the Git LFS media host.
- The documentation is a site with search: [cds-text-sync.pages.dev](https://cds-text-sync.pages.dev), built from the repository's Markdown.

---

### Version 4.1.0 (2026-11-06)

_What changes against 4.0.0. Nothing to do on upgrading: run the installer line again._

**Trend and trace on the PLC**

- `cts trend set` picks the variables a Trend Recording `CtsTrend` records in fixed slots, gated by `GVL_CtsTrend.xRecord` (off from a download on); `cts trend on` and `off` switch it on the PLC. `cts trend pull` copies the PLC's trend file in a pause of the recording and merges its samples into this PC's database of the trend; `cts trend query` asks it with one read-only SQL statement. A failed pull leaves no partial file. `cts guide trend` walks through it.
- `cts trace` makes and changes the IDE's Trace `CtsTrace` of the active application while online (variables, task, every, samples, a trigger with edge, level and post, a condition). `cts trace start` downloads only the trace and starts it, `stop` stops it, `pull` reads the PLC's buffer into a CSV with a summary per variable, without a login, and `remove` deletes it from the PLC and the project. `cts trace set` gives the time a sample takes and the time the buffer holds. `cts guide trace` walks through it.

**Feedback**

- `cts diag` prints what a bug report needs: the cts, Windows and git versions, whether the CODESYS menu entry is up to date, the IDEs with an agent and the sync folder's git state as settings and counts. It names no file, object, branch, project or path.
- The quick window's More > `6` Report a problem makes a report for a GitHub issue or the Discord server: `cts diag`, the failure shown and this IDE session's cts runs and agent errors, with the names the agent knows, paths and quoted text replaced. It goes onto the clipboard and into a text file to read before sending. The link under a failure is now Report and makes the same report; it no longer copies the run's whole output with names.

**FSM**

- The FSM window's Live button paints the step the PLC is in and the transition that led there, read a few times a second while the IDE is logged in. It offers the state variable's path in each instance of the block the declarations make, or takes a typed one; a state written as a constant or an enumeration member is found by its number.
- `cts fsm` gives each machine the paths to read online (`watch`) and each state the numbers it stands for (`values`); `cts fsm NAME` names the `cts read` that shows the state.
- `cts fsm --svg FOLDER` writes the FSM window's GRAFCET drawing of each machine as an SVG file on white, for a document or a review; hovering a step or a transition shows its line and the code behind it. It works with `--disk`, so no IDE is needed.

**Diagrams**

- `cts diagram classes [NAME]` prints a mermaid classDiagram of the sync folder's project, offline: inheritance, interfaces, the blocks and structures a block holds and the ones it only refers to (one line per pair of classes, naming the members), with each class's inputs, outputs, methods and properties. With NAME the classes around it, a line only between classes a step apart; without it the inheritance alone. Many classes tied to one class alone print as one list.
- `cts diagram calls [--from TASK|NAME]` prints a mermaid flowchart of who calls whom from the tasks down, `--depth` calls deep; a node says how many callees it leaves out, many objects one node calls that call nothing further print as one list, and a task's graphical program shows as having no text.
- `cts diagram view` writes every call, class and state machine drawing of the project into one HTML page and opens it: a list on the left, a canvas that pans and zooms, a click on a node to go to it, light and dark. The page carries mermaid, so it needs no network and can be sent as one file. In the IDE: quick window More, `7` Diagrams.

**Sync**

- A text object in the folder of a new device, application or other new container is created in the same import; before the import refused with "no IDE parent for new object" and a second run was needed. (Reported by YoSiem in #73.)
- A new persistent or task-local variable list is created as its own type; before the import created it as a plain GVL and failed half way. (Reported by YoSiem in #73.)
- A file moved into another application, or between an application and the project's POUs, deletes its object and makes it new there; the IDE kept compiling a moved object where it was. Renames and moves within one application still keep the object. (Reported by YoSiem in #73.)
- A Windows device name (`COM1`, `CON`, `AUX`, `LPT1`, ...) gets a `_` after it in its file name, so a serial interface `COM1` is `COM1_.xml`; before Windows opened the device and export recorded no base. (Reported by YoSiem in #72.)
- A member in a folder below its POU keeps the folder: export writes `Folder="..."` in the cts pragma above it and import moves it there; before cts did not see such a folder and an edited method in one refused the import.
- `cts import` makes a new object-like container (a Trend Recording Manager) from its `.cds-object.xml` before the objects in it.
- `cts import` names the objects only the IDE changed, which it leaves as the IDE has them (`ide_changed=N`, one line each); the quick window says Shift+1 makes the disk win.
- `cts import --save` with a conflict left does not save the project; before it saved the IDE's half-imported state.
- `cts compare` lists an `.xml` or `.csv` object deleted in the IDE as deleted when it reuses its cache of the IDE; before it showed it unchanged until `cts compare --full`.
- An error inside cts during compare is reported as `internal` with its type, not as a refusal or a quiet full export.
- A git command cts runs is stopped after ten minutes and the call names it; before a hook or credential helper waiting for input held cts forever.

**Commands**

- `cts new interface` makes an interface; `cts new` takes `--extends` and `--implements`, and an interface property has no accessor bodies. `cts import` creates a property below an interface.
- `cts guide tests` sets the test application up from files (copies of the device, application, Library Manager and Task Configuration, simulation on, `cts lib add CmpLog`, one import) instead of CODESYS menus.
- `cts lib add` takes the namespace the library's own properties name, as CODESYS does; before ModbusFB got `LibraryCategoryIds`.
- `cts build` names a qualified-only library only when it holds one of the unknown names.
- `cts read --until` refuses `NAME=VALUE` with the form it takes instead of waiting out its timeout.
- `cts read-object --path` matches whole path segments: `A/MAIN` no longer matches `AppA/MAIN`.
- `cts visu from-svg --gvl` matches GVL files and variable names regardless of case, as ST does; before an existing `xRun` did not cover `XRUN` and a second declaration was added.
- `cts snapshooter tree` and `diff` name each leaf's type and each difference in the short answer.
- `cts plc-log` keeps an entry with a line break in its text on its one line.
- `cts status` does not count a `.project` folder holding only the open project file as uncommitted.
- `cts docs` refuses an output folder that could replace project files, keeps same-named libraries of different vendors apart and sees task assignment changes.
- `cts analyze` reads `.st` files as strict UTF-8, as import does, and two runs at once no longer write into one temporary state file.
- `cts --timeout N` before the command is the global flag; a timeout takes more than 0 and at most 86400 seconds.
- The Next line after a dialog presses its OK, else the button Enter presses; a login refused with "Gateway not configured" points at `cts scan` and `cts connect --ip`.

**Agent**

- `ping` reports the agent's uptime from a monotonic clock; a clock set back made it negative.
- Stopping the agent closes a connection accepted meanwhile and releases the pipe name.

---

### Version 4.0.0 (2026-10-26)

_What changes against 4.0.0-beta.3. Coming from 3.4: [docs/upgrade-4.md](docs/upgrade-4.md) is the short version, the three beta sections below are the whole of it._

**Upgrading: what changes**

- The sync folder's `.gitattributes` keeps every file as written (`* -text`). Before, on a PC whose git converts line endings (`core.autocrlf true`, Git for Windows' default), git listed the files an export wrote as changed though their content was the same. `cts set-sync-folder` adds the line to an existing repository and gives the files git checked out with CRLF their LF back; the quick window offers that once an IDE session where git converts them. Commit `.gitattributes` so every PC of the team gets it.

**Sync**

- An import is refused before it writes anything when an object it would change was edited in the IDE after its plan read it (an edit made while a merge window was open, say); run it again to carry the edit.
- A view file is written to a file beside it that then replaces it, so a write cut short leaves the old file whole (`~cts-*.tmp`, which the sync folder's `.gitignore` names).

**Agent**

- A start that fails part way stops what it started, and a stop stops every part though one fails, naming the failed ones.

---

### Version 4.0.0-beta.3 (2026-10-23)

_What changes against 4.0.0-beta.2._

**Upgrading: what changes**

- An entry's `Path` in a native `.xml` file holds its ancestors' object names, not the labels the IDE shows (`Plc Logic`, not `PLC Logic`), so a file reads the same from every PC. The first `cts export` after the update rewrites `Path` in the native files of a repository exported where the two differ: a one-time diff to commit, with no change to the objects. `cts compare` leaves `Path` out of a native file's content, so a file another PC wrote with other labels is unchanged, not a modified one an import replaces or refuses.
- A project's files never carry its id: `Project Information.xml` leaves `cts-project-id` out as it does `cts-source`, so the first export after the update drops that entry from it. Importing a copied folder no longer gives the copy the original's id, and `cts set-sync-folder --new-id` takes a copied folder whose `cds-text-sync.json` still names the project.
- `cts plc-log`, `cts plc get` and `cts test` take the file to save as `--out PATH`, as `cts docs` does; `--output` is only the answer's format.

**Sync and merge**

- Objects whose edits on disk and in the IDE overlap open a conflict window from the quick window's `1` and `2`: it lists them, shows one side by side with the differing lines marked, and takes Disk wins, IDE wins or Merge by hand for each, or Force for all. `cts import`, `cts sync` and `cts export` take `--take [KEY=]disk|ide`, repeatable, for one object's side or every one's.
- A text list or an `.xml` object both sides changed is merged; an overlap is a conflict carrying both texts, which `--take` settles and the conflict window shows.
- A removed and an added object whose texts are alike are one rename: the object keeps its GUID, and its members move with it (one at its old place keeps its GUID and takes the new text, one it lost is deleted, a new one is made below it).
- The IDE's tree is keyed by the names its files carry, so an object named `A/B` is found under `A_B`, not refused as not in the IDE; a changed native object whose file has a `__<guid>` suffix is found by its GUID when a sibling has its name.
- A new native object at the view's top, or a project-level one in `POUs/`, goes to the project root. A plain folder whose directory left the disk with its objects is deleted, and one whose directory a move left empty goes with its objects.
- An import or sync gives the sync base every file the disk and the IDE already agree on, so `cts build` no longer names such a file as not imported after every sync; a file only moved since the base is not named either. `cts import --dry-run` lists the folders the import would delete.
- A project file older than the folder (saved before the last import, or a pull came since) is brought up to date, not taken for IDE edits, and `cts status` says how many commits it is behind.
- A view read that fails is tried once more, then named as `read_failed` with its file, not refused.
- A task call whose ObjectTypeGuid is empty (V3.5 SP20 Patch 1) is known by its class: the view leaves it out, and the calls a load adds are no IDE edit.

**PLC and tests**

- `cts download --online-change` changes the running application, logging in unchanged first; a change only a download can carry is refused.
- `cts test` ends its wait on an exception, a stop or reads that stop answering, and quotes the exception; it names a boot application made on download. `--repeat N` counts every run in `passed=` and `failed=` (`per_run=` is one run's tests). `cts plc-log` hints at known runtime lines.
- `cts read` expands a name deep in a path (`fb.array`) by its own type, an `ARRAY OF STRING(n)` to its elements.
- `cts raw` sends a value like a GUID that starts as an out-of-range number as a string; a create into a folder names the folder (`folder_guid`).

**Libraries, build and analysis**

- `cts lib add` takes the library's own namespace and `--placeholder` references it through a placeholder (a project with no Library Manager gets one at its root); `cts lib redirect` fixes a placeholder's version; a reference to version `*` names the newest version installed on this PC.
- `cts build` and `cts docs --show` name the installed library that holds an unknown name, including libraries installed after the IDE started. `cts docs` says of a library with no pages whether its comments are plain text or its pages are not written yet.
- New `cts project new` makes an empty project or library from the installation's template, with no IDE.
- `cts analyze` reports fewer false findings (CTS0015, CTS0035, CTS0047, CTS0050, CTS0051, CTS0091) and takes `--severity danger|suspicious|style` to keep only findings that severe or worse; new CTS0101: a `///` comment after a declaration documents the one below it.

**Answers**

- `cts verify --json` carries every problem of a stage (the text answer still shows the first 20 and names the rest); `cts new` and `cts verify` name their next commands as `Next:` lines, as the other commands do, and `cts new` prints its note.
- `cts status` no longer promises an import when `cts compare` finds nothing to bring in; `cts compare` without a sync base says its counts cannot tell which side changed.
- A command run inside another sync folder than the IDE project's warns and names the folder it works on. `cts agent list` names the `cts dialog answer` line for an IDE a dialog blocks.

**Install**

- `cts install` updates and checks every ScriptDir that holds an install, held files included; the warning about an agent of another build names the IDE's ScriptDir.
- The setup archive leaves out the tests, whose paths passed Windows' 260-character limit when setup unpacked a commit from `main`.

---

### Version 4.0.0-beta.2 (2026-10-20)

_What changes against 4.0.0-beta.1._

**Upgrading: what changes**

- The built-in deny list no longer has `delete_pou`: deleting all of an object's files deletes it in the IDE unless the project denies that key, and a denied delete refuses the whole import, which the refusal says.
- `cts commit` and the quick window's `5` Commit the disk and `6` Commit the disk, publish commit the folder as it is on disk, not the IDE; they warn when the IDE differs, and the message prompt counts the IDE edits `2` IDE -> Disk would carry first.

**Sync**

- Folders of the POUs tab work like the folders below an application: export writes `<Folder>/.cds-object.xml` with its objects inside (before, they landed at the root of `project-view/`), and import creates objects and folders in them and moves objects between them. A new folder at the root of `project-view/` goes to the POUs tab, and an object moves between the POUs and the Devices tab and to the root of `project-view/` both ways. A folder renamed on disk or in the IDE keeps its GUID; `cts sync` removes a folder the IDE deleted with its files, and `import --force` brings a folder and its objects the IDE deleted back from disk. An IDE body added to an object whose `.st` had no `// --- implementation ---` line reaches the file.
- An object goes into the folder of its parents' names even where CODESYS records other labels for them (a project a script made: a task configuration named `TaskConfiguration`, labelled `Task Configuration`, below `Plc Logic`, labelled `PLC Logic`), so its files no longer split into two folders that differ in case or spacing. `cts compare` names folders git tracks in two spellings that differ only in case, which Windows holds as one.
- A view file changed on disk while `cts import`, `cts export` or `cts sync` runs (by an editor or another program; cts commands wait for each other) is not overwritten, and its sync base does not take that change: the answer names it (`changed_meanwhile`) and the next `cts compare` shows it. A new file whose object the IDE did not take (`unapplied`) stays out of the sync base, so the next sync carries it again instead of taking the IDE's side.
- An object, text list or save the agent refuses during `cts import` or `cts sync` is named (`unapplied`, `save_error`) and the rest still lands and is answered; a call with no reply in time or over a broken connection ends the command, its outcome unknown, and the answer says the IDE may hold part of the changes: `cts compare` shows what still differs and running the command again carries the rest.
- `cts import` and `cts sync` of several large screens read every one back; before, a screen past the agent's first reply was reported `unapplied` though it had landed.
- `cts compare` names an ignored file the IDE holds otherwise than the disk, and `cts import --include-ignored PATH` carries one; its sync base then takes the file, so carrying it back later works the same way.
- An XML object saved by one CODESYS version and exported by another (an SP16 Library Manager opened in SP22, which writes an unset field as `<Null>` where SP16 wrote an empty `<Array>` and adds empty fields) compares unchanged.
- A folder on a mapped network drive, a `subst` drive or behind a link is the repository's root when git's own root is (git names it by its UNC path or target). `cts set-sync-folder` without a path offers the git repository a project lies in, where a folder beside the project inside that repository was always refused.

**IDE, PLC and dialogs**

- Every call of a command names the project it began with, and the agent refuses it (`project_changed`, nothing done) once the IDE has another project open. With a copy of the project open in a second IDE, a command without `--target` names both project files and `CTS_TARGET`.
- A question the IDE showed and closed again while a command ran is named under its line (`dialog seen meanwhile`, `dialogs_seen` in `--json`). `cts project open` names a dialog the load leaves on screen (Project Environment) with its answer line, `cts agent list` names the dialog an IDE is blocked by, and `cts project open --launch` refuses at once in session 0.
- `cts project close --save|--discard --quit` closes the project and exits CODESYS; the refusal for unsaved changes names `--save` and `--discard`.
- `cts reset` answers once the application has stopped, so a `cts start` right after it starts the application; a reset the deny list refuses points to the download it allows.
- `cts write` confirms a number only when the read-back is the value written: a whole number exactly, a REAL as one float, any other number as one double.
- `cts connect` and `cts download` say under their line that the IDE stays online. `cts download` and `cts test` say `saved=by-ide` when CODESYS saved the project on its own while they ran; in a repository with no commit yet, `cts download` says that, not each uncommitted file.
- `cts plc-log --tail 0` prints every entry. `cts project device-types` names `--filter` first when its list is long.

**Tests and build**

- `cts test --plc` runs the tests on the device's PLC, and `--repeat N` runs them N times (a warm reset between runs when the deny list allows it) and names each failing test with its run. Each run waits for its own records, which reach the runtime's log a moment after `TestResult.Done`; a run whose `TEST_START` does not come did not run and fails.
- `cts build --all-objects` marks the messages of objects no task calls `not called by any task` (`not_called` in `--json`); errors that name an unknown type or identifier come with the namespaces of the libraries the Library Manager references qualified-only.

**Libraries and docs**

- New `cts lib` lists the library references, and `cts lib set --qualified-only`, `lib add` and `lib remove` change them on disk for `cts import`.
- `cts docs --show NAME` prints one library symbol (`Standard.TON`, `NBS.TCP_Client`) without writing the bundle.

---

### Version 4.0.0-beta.1 (2026-10-18)

_What changes against the 3.4 releases, by area; the step-by-step history is in `git log`. The short version is [docs/upgrade-4.md](docs/upgrade-4.md)._

**Upgrading: what breaks**

- `cts` is `cts.exe` alone (.NET Framework 4.8, which every PC with CODESYS has): no Python, no pip package. The installer puts `products\codesys-agent\dist` on the user PATH and offers to remove an old pip `cts` that would shadow it.
- The CODESYS menu has one entry, `cds-text-sync`: it starts the in-IDE agent and opens the quick window (Alt+Q). The `Project_*` scripts, the IronPython daemon and the pywebview windows are gone. `cts install` deletes nothing an older release left in ScriptDir: it names each old `Project_*.py` still listed under Tools > Scripting, which no longer works, for you to delete.
- A 3.x sync folder is not taken over: start in a new folder (`cts set-sync-folder` refuses one with `.dump/manifest.json`), then `cts export` the project into it.
- Git is required: the sync folder is a git repository (`cts set-sync-folder` sets one up), and the commands refuse a folder that is not one.
- A project finds its sync folder by an id (`cts-project-id` in Project Information) and this PC's `%LOCALAPPDATA%\cds-text-sync\projects.json`, not by a path stored in the `.project`; `cts status` names the folder `cts set-sync-folder` takes.
- The deny list is the `deny` array of the sync folder's `cds-text-sync.json`; the `cds-daemon-config` project property is no longer read.
- Analysis settings move from `cts-analyze.toml` to the `analyze` key of `cds-text-sync.json`, suppressions to `.cts-analyze/suppressions.json`; `--sarif FILE` replaces `--format sarif`. CTS0025 and CTS0045 are retired, and some findings get new fingerprints, so a baseline shows them stale once.
- The compare and merge programs are git's (`diff.tool`, `merge.tool`): `cts tool compare|merge NAME` and the `cts.compareTool`/`cts.mergeTool` keys are gone, and the Quick-window Settings page keeps only the program digit 7 opens.
- Commands gone or replaced: `cts ui`, `config ui`, `daemon start|stop`, `snapshot`, `last-result`, `text-status`, `app-state`, `update-pou`, `delete-pou`, `project-info`, `discover`, `engine`, `patch save`, `pou`, `rp`, `agent watch|bench|probe`; `read-vars` (`cts read` takes several names), `variable-map|snapshot|restore` (`cts snapshooter`), `install-menu` and `where` (`cts install`), `visu-lint` (`cts visu check`), `fsm ide|scan|show|ui` (`cts fsm`, `--disk`, `--mermaid`).
- Options gone or renamed: `docs --output` is `--out`; `import --whole|--no-refresh`, `sync|merge|project update --merge-tool`, `compare --tool desktop|difftool` and `verify --probe-timeout` are gone.
- The files on disk have no settings: `layout`, `view_root`, `profile` and `projections` are gone with the settings only the IronPython menu read (a `cds-text-sync.json` that still has them is read without them; the view is always `project-view/`, every textual object `.st`, every text list `.csv`). A text list's `.xml` no longer holds its rows: the first `cts export` or `cts sync` rewrites those files. `quick_key` is the one setting left, and `cts config` has no `--layer`.

**Sync: by objects, one `.st` per POU, git as the engine**

- `cts export` writes a POU or interface with its methods, properties and actions as one `.st` (`METHOD … END_METHOD`, `ACTION A_Reset:` … `END_ACTION`), and an `.xml` beside it only for what the `(* cds-text-sync: … *)` pragma cannot carry (it carries the build properties, POULevel, SpecialFunc, a task-local GVL's TaskForWrite and the like; `cts import` sets them, a removed one back to its default). A CFC, FBD, LD or SFC POU is an `.xml` with each member, ST ones too, an `Owner.Member.xml` beside it. `cts guide commands` and docs/scripts.md have the table of which object becomes which file. Two exports of unchanged content are byte-identical: no TimeStamps, sorted keys, no Library Manager placeholder resolutions.
- `cts compare`, `cts import`, `cts export` and new `cts sync` go object by object through the agent; nothing exports the whole project. The sync base `refs/cts/base` tells which side changed; `cts sync` carries both sides and merges edits that do not overlap, an overlap is a conflict (exit 2, `--take disk|ide`, for XML objects too). `--force` makes one side the other and keeps what it overwrote on `refs/cts/overwritten`. Text, XML objects (tasks, screens, devices, the Library Manager), text-list rows, new objects and folders, renames, moves into another folder (the object keeps its GUID) and deletes travel this way (an object deleted or renamed in the IDE leaves the disk too, and an `.xml` beside a `.st` follows the IDE's settings, written as `cts export` writes it or removed); `cts import --dry-run` shows the plan with its renames, moves and conflicts. A device's or folder's changed `.cds-object.xml` goes into the IDE like any XML object (a device of another type or version on disk is refused with the `cts project change-device` line that makes the IDE's one match), and a Library Manager that comes from disk loads the libraries it names (one that does not load is named). `sync --save` saves the project after a successful sync that changed it. The `cts guide commands` Files on disk section shows minimal `.st` templates and the sync refusal points there when a closing line is missing.
- `cts sync` labels each change `disk -> IDE` or `IDE -> disk`, and labels a merged change `merged`.
- A folder whose last object, a screen or another XML object, is deleted on disk goes from the IDE too, as one emptied by a deleted `.st` does.
- `cts compare` says the paths it lists are of files under `project-view/` in the sync folder; its JSON names that folder as `view`. An object changed in the IDE and on disk is marked `changed in the IDE too`, with the `cts import --dry-run` that tells whether the edits overlap.
- An object kept as XML that both sides changed is merged element by element: in `cts import`, `sync` and `export --tool`, and as git's merge driver for branches (`cts hook merge-driver`, set up by `cts set-sync-folder`), so two branches that each add a program call to one task keep both.
- An alarm group's `.csv` carries each alarm's message, a `Message` column and one per language, and `cts import` writes an edited message into the group's message list; that list no longer has a `.csv` of its own, and the other alarm columns stay the IDE's.
- A text list's rows are only in its `.csv`; its `.xml` keeps the rest, and `cts import` gives the IDE a changed or new `.xml` with the `.csv`'s rows, so a text list can be added or deleted from disk. Its languages can change in the `.xml` and the `.csv` at once: the rows go with the `.xml`. `visu from-svg` adds new captions to `GlobalTextList.csv` only. The `.csv` lists the rows by TextID, so a row the IDE adds does not reorder the file, and `cts import` matches rows by TextID whatever their order: a new row goes to the end of the IDE's list.
- New native `.xml` objects imported below a folder stay in that folder.
- Git's ignore rules (`.gitignore`, `.git/info/exclude`) leave view files out of export, import and compare: a colleague can leave the task configuration or the alarms to the owner.
- Speed: compare re-renders only the objects whose IDE TimeStamp moved (all of them once after a new cts build), git says which files differ from the base, an unchanged native object is not exported again, and `cts export` answers from git when no object changed since the base. A large project compares in seconds after its first run, and the agent runs that compare itself while nobody works (no input and no cts command for 15 s, after the project's objects changed), so a person's next compare, the quick window's header among them, finds the IDE side done.
- Git commands: `cts commit -m MSG [--tag NAME]` (sync, then commit; never a `*.project`), `cts branch`, `cts checkout TARGET [--disk-only]`, `cts log`, `cts merge BRANCH [--preview] [--take PATH=ours|theirs]`, `cts push`, `cts open` (the sync folder in your git program; branches are merged there, not in CODESYS). `cts status` names the branch, commit and uncommitted changes.
- `cts download` records the commit it put on the PLC; `cts plc-crc` and `cts log` name it. `cts download` and `cts connect` name the PLC they reached (`plc=`: the runtime's name, its address, or `simulation`). Uncommitted changes now suggest `cts commit` without suggesting stashing. After a commit or a full import Project Information carries `cts-source` (`main@1a2b3c4d · 2026-10-16 14:02`).
- `cts export` leaves a `.st` whose objects are the IDE's but for blank lines at a part's edges or the order of its methods, as `cts compare` calls it unchanged: a hand-written file no longer turns into a git diff on the first export.
- A sync folder remembers the project file its last export came from: with another copy open, compare says `base=other` and `cts sync` refuses.
- `cts compare` and `cts import --dry-run` mark an object deleted in the IDE (`ide_changed NAME FILE: deleted in the IDE`) and point to `cts sync` for it, not to `cts read-object`, which cannot find it; `cts read-object --body` reads a folder or the Visualization Manager too (its `.cds-object.xml`).

**Quick window (Alt+Q)**

- `1` Disk -> IDE and `2` IDE -> Disk merge an object both sides changed and open overlapping edits side by side in the merge program; Shift+1 / Shift+2 make one side the other (`--force`). `3` Compare (the disk, or the IDE against a branch), `4` Switch branch (a new branch on its first row), `5` Commit, `6` Commit and publish (the owner) or Pull and update (a colleague), `7` Open the sync folder in your git program, `8` Settings, `0` More: Format ST, the agent's activity, the line for an AI agent, the FSM map, the analysis findings.
- The header shows the branch, its last commit, `↑↓` against its upstream (fetched quietly) and what changed on each side; a row that cannot run now says why; a failure has a Copy link with the whole output.
- Settings: the sync folder, the program `7` opens, This PC (owner or colleague), the quick key (also `cts config set quick_key`), and Permissions, the deny list no cts command can change.
- With no project open it lists the known projects; a project without a sync folder on this PC opens on the sync folder row.

**Working as a team** ([docs/team.md](docs/team.md))

- The project file in the repository is its owner's: `cts commit --publish` commits it under Git LFS. A colleague's `cts project update` closes the project without saving, puts the published file back, pulls, imports the branch over it and saves.
- On a colleague's PC the project file is hidden from git (`skip-worktree`), a `pre-push` hook (`cts hook pre-push`) refuses a push to the default branch or of a `*.project` change with each reason on its own line, and the IDE's Library Manager and Project Settings stay off the disk.
- The role belongs to the PC (`projects.json`): `cts set-sync-folder --owner|--colleague`, or This PC in Settings.

**The in-IDE agent, the PLC and online commands**

- `cts read` suggests the closest declared names from the sync view when the PLC does not know a name (`did you mean: GVL.fbMotor1.tFbTimeout`).
- An empty `cts plc-log --cts` result says that ST code must log a `CTS|` marker to create records and points to `cts plc-log --tail N` for the raw log.

- The agent serves every IDE and PLC command, also while a dialog is open: a command a dialog blocks exits 3 with the ready `cts dialog answer` line, `cts dialog` reads it, and an unknown word after a command names its plain form and subcommands; a dialog that opened and closed while the command waited is named in the refusal. `cts connect` calls an application it creates on the PLC `app_created` in text and JSON.
- `cts connect [--ip]` logs in without changing what the PLC runs (`--ip` also gives the device the name that PLC reports, so a later login does not stop at "another device"; when no PLC answers it says whether this PC reaches the address at all); `cts download` downloads without dialogs and waits until the application is ready (`--ready-var`). New: `cts scan` (the gateway's Scan Network, with each PLC's IP), `cts reset --kind warm|cold|origin`, `cts boot-app`, `cts plc-log`, `cts project set-credentials|simulate|list-devices|device-types|change-device` (`change-device` is the IDE's Update Device: another device type or version; `list-devices` names what each device is and takes `--device`, which `device-status` had).
- `cts read` reads several names in one call, samples (`--samples`, `--interval`) and waits (`--until`); `cts write` writes several pairs in one PLC cycle and reads each back (`confirmed=`). Values are spelled by the IDE's own literal converter.
- New `cts plc info|ls|get|put|rm|mkdir|mv`: what the PLC runs (runtime, device, each application with its state and the project it came from) and its files, with the IDE offline: each command connects to the device for its run and leaves a login as it was; `cts plc-log` too no longer needs `cts connect`. `get` and `put` check the copy against the CRC32 the PLC computes for its file; `rm` removes a full directory only with `--recursive`. They replace `cts raw plc_files|plc_fetch|plc_upload`; `put`, `rm`, `mkdir` and `mv` answer to the deny list key `plc_upload` (denied by default).
- While the IDE is online every project edit is refused (`cts disconnect` first; the refusal names the command to repeat, `cts sync` or `cts commit` too); `cts status` says what works.
- With several IDEs open a command goes to the one whose project's sync folder holds the current folder; `--target` and `--expect-project` choose and check.
- Every command answers with a verdict line first (`ok|partial|error <command> key=value …`), then what to act on and `Next:`; `--json` is the payload, a failure's too (`message`, `next`).

**Tests and CI**

- `cts guide` names the ST unit test job and says a clean `cts compare` lets the deploy job skip `cts import`.
- New `cts test`: ST tests in a test application on a device in simulation, each logged through CmpLog, the log kept as a file; tests never reach a real PLC.
- `cts verify` (analyze, sketch lint, build, `--with-test`, `--deploy`) gives one status per stage on its line; `.test` plans run through the agent.
- `cts build` names the `.st` file, line and column of each message and lists the warnings; `--all-objects` also checks the objects no task calls; `--app NAME` makes another application of the project the active one and compiles it.

**Analysis, format, docs**

- `cts fsm` lists an object's transitions in source order, the order its `IF`/`ELSIF` branches are tested, and says its line numbers count from the implementation's first line; the state it starts in comes with where that is from (the declared value or the integer's default 0).
- `cts analyze` has 94 rules (new: CTS0100, an object no task, event or screen reaches), tuned on a large project for far fewer false findings. It analyzes only what CODESYS builds and reads the Library Manager, I/O mappings and screens; `--path` and `--changed` narrow the report, which ends with counts by rule. A project of 650 objects with 108 MB of screens takes seconds. The findings window (More, `5`) belongs to the agent. A run that exits non-zero (findings at `--fail-on`) says `error analyze`, as `cts verify` does.
- New `cts fmt [NAME] [--write]` for the IDE's code and `cts fmt --disk` for the files: indentation in editor columns, aligned declaration tables, spacing inside a statement left as written; More `1` shows each change side by side.
- New `cts new KIND NAME` writes a POU, GVL, DUT or member as a `.st` file for `cts import`.
- `cts fsm [NAME]` lists the state machines with their transitions and what looks wrong; the FSM window (More, `4`) draws them.
- `cts docs` writes `cts-docs/v4` for an AI agent: a card per object with its calls, callers, tasks and globals, a page per library.
- `cts guide` prints a map of a long guide (`--section`, `--all`); bare `cts guide` lists the common jobs as command sequences, and `cts guide --help` names the topics. An unknown command names the subcommand it matches (`cts list-devices` → `cts project list-devices`).

**HMI screens**

- The `cts visu` commands run in cts.exe: `from-svg` builds a screen from an SVG, `check` replaces `visu-lint`, and `types`, `describe`, `list`, `capture-frame`, `to-svg`, `preview` and the `.visu/` sketches (`new`, `lint`, `bind`) remain.
- `from-svg` fills a screen that is still empty and a project whose global text list is empty (CODESYS writes both lists self-closed). `--gvl NAME` adds to the project's GVL of that name in whatever folder it lies (a new one still goes to `POUs`); when several carry the name it writes nothing and asks for `--gvl-file`.
- A text field built by `from-svg` or `visu add` shows its value in the online visualization; it used to stay blank there, though the editor drew it.
- A plain `<rect>`, `<circle>` or `<ellipse>` is the IDE's rectangle with its bindings: `data-text` (centred, a format with `data-text-var`), `data-color-var` with `data-on-fill`/`data-on-stroke` (the colours while the BOOL is TRUE), `data-fill-var`/`data-stroke-var` (DWORD colours) and `data-cds-action`, so one shape is a rack cell that shows, colours and answers a click. `visu bind --text-var` and new `--color-var` bind shapes, `--gvl` declares their variables, `to-svg` writes them back.

**Install**

- `$env:CTS_BRANCH = "<branch>"` before the `irm … | iex` line installs a branch; `CTS_ARCHIVE` installs from a zip (`install.cmd` in a kit). An update keeps `projects.json`; a release up to 3.4.1 picked in the version menu is handed to its own installer.
- `cts install [--toolbar] [--all] [--check]` writes the menu entry, the agent and the toolbar button. Tested on CODESYS V3.5 SP22 (x64) and SP16 Patch 9 (x86). `cts --version` names the build commit.

**Development**

- The agent and cts.exe ship prebuilt in `products/codesys-agent/dist` (Git LFS), built by `tools/dist.py` in a commit of their own after the change.
- Dead code fails the checks (vulture, the agent build, `tools/DeadSymbols`).

---

### Version 3.4.0 (2026-10-07)

**PLC runtime log (`cts plc-log`):**
- With no options, `cts plc-log` prints the last 20 entries of the default logger and includes the logger list; `--loggers` lists them alone.
- `cts plc-log` reads the whole log: the runtime answers in batches, and the entries after the first batch (often after its "LOGGING BUFFER OVERFLOW" line) used to be missing, so the tail stopped at an old time.

- New `cts plc-log` reads the PLC runtime log (CmpLog) over the online device: no arguments lists the log files, `--file NAME` selects one, `--tail N` prints the last N lines, and `--output PATH` saves the whole file. With `--cts` it keeps only entries carrying the generated `CTS|<level>|<CODE>|<TAG>|k=v;k=v` marker and returns the well-formed ones as JSON records (`time`, `level`, `code`, `tag`, `fields`, `raw`) in `records`; `--level M|V` and `--code CODE` filter `records` and imply `--cts`. A marker line that does not parse is reported in a separate `malformed` list (`time`, `raw`, `parse_error`) with a `parse_errors` count that no filter changes, so bad lines can neither hide behind a filter nor be mistaken for events. Parsing runs on the CLI side (the IronPython daemon stays a plain reader); because the daemon returns only a tail, a plain `--cts` read saves the log into a temporary folder and reads the file there. `plc_log` also gets its own entry in the daemon timeout profile (minimum 60 s) for full-sized logs.

**Per-user settings and `cts config`:**

- Settings are now layered: code defaults, then a sparse per-user file, then the project's `cds-text-sync.json`. The per-user file is `%APPDATA%\cds-text-sync\defaults.json` on Windows and `$XDG_CONFIG_HOME/cds-text-sync/defaults.json` (or `~/.config/...`) elsewhere; it holds only the keys you changed, so a key added in a later version keeps its new default. Format keys (layout, view root, sync mode, profile, projections, view kinds) only seed a project that has no settings file yet; behavior keys (verbose logging, advanced debug, completion popup, pre-import backup, retention) are inherited at runtime unless the project file pins them. A view root in the per-user file is relative to each project's sync folder.
- The project settings file moves to schema version 2. A version-1 file (or one without a version) is migrated on the next save: a behavior value equal to the code default stops being pinned and starts inheriting, while a differing value stays pinned. Reading never rewrites the file.
- New offline `cts config` command. `cts config show` prints each effective setting with its source (`code`, `user` or `project`) and class (`format` or `behavior`), plus both files with their status and version; `--json` emits the same as a machine-readable object. `cts config set KEY VALUE` and `cts config unset KEY` change the per-user file by default, or the project file with `--project`; a project set of a behavior key pins it, an unset removes the pin. No daemon is required.
- The CODESYS project options dialog has two tabs. `General` edits the per-user file: its path, the format values new projects start with (view storage, custom view root, profile, text-first mode and the derived-view lists), the five behavior values, and `Reset to built-in`. Reset now empties the per-user file on the next save — including a projection or kind the dialog cannot show, and a key set with `cts config` — while an edit made after it is kept on top of the empty base. Cancelling still writes nothing. `Project` edits this project's file — the format controls as before, plus a behavior block that is either `Same as General`, greyed and following the General values live, or `Own for this project`, which pins all five in `cds-text-sync.json`. Saving writes the per-user file first and the project file only if that succeeds.
- The options dialog fits a small screen: 640×470, resizable, with both tabs laid out as two columns (format on the left, behavior on the right). The derived views are checked lists that show the profile's own defaults, so every option stays reachable. A field locked after the first export (view storage, custom root, text-first mode) explains why on hover, and so does a behavior control greyed by `Same as General`.
- The daemon settings no longer carry a second, differently formatted copy command. The Copy button has one form, `!cts --target ide-<pid> …`. A config that still stores the old `copy_command` key keeps working; the key is simply ignored.

**Operating guides ship with the CLI:**

- New `cts guide [TOPIC]` prints the operating guides (`workflow`, `commands`, `visu-svg`), and `cts guide <topic> --file <name>` reads a file shipped with a topic such as an example sketch. The guides are package data, so a pip/irm install now carries them and they always match the installed CLI version; `cts --help` points at `cts guide` as the first step. Unknown topics exit non-zero and list the valid ones. The `skills/` SKILL.md files are now thin wrappers that tell an agent to run `cts guide`, and the reference and example files they used to duplicate moved into the package.

**Working against a live PLC:**

- Project edits are refused while the IDE is online. `cts import` and the sync-folder and simulation-mode changes stop before they touch the project, the manifest or any file. The guard also catches a session the daemon did not open itself (Login pressed in the IDE after the daemon started), which used to let an import through and leave the new objects half-applied.
- `cts download` waits for the application to run (30 s budget, `--ready-timeout`; `--ready-var NAME` also requires that variable to change between two reads; `--no-wait` skips it). New `cts wait-ready [--var NAME] [--timeout N]` is the same wait for a Login or Download done by hand.
- Every daemon reply carries a `context` block (project, IDE id, cached PLC state, whether project edits are allowed, an optional hint) built from the cached view, so it costs no IDE call; text output ends with one `[ctx]` line. Response timestamps are ISO-8601 UTC with a trailing `Z`.
- The daemon is served from a WinForms timer instead of a loop inside the running script, so CODESYS no longer sits in "Executing script ... CANCEL" for the daemon's whole life: a download's progress paints and the PLC's stop/start is visible. A timeout leads with the verdict ("daemon busy with <method> for N s") and one action.
- New `cts snapshooter` drives the Snapshooter's tree/take/diff/restore from the command line; `restore` is a dry run unless `--apply`, and the command stays behind the daemon's deny list because `take --out` and `restore --apply` write a file and the PLC.

**Reliability and internal cleanup:**

- Checks for in-IDE agents from before this release are gone (an agent that exported the whole project for `read-object --body`, one that answered bare documents to `objects.export`, the `method_not_found` code no agent sends), as are the test-only `clear_registry_cache` and `DISPATCH_NAMES`; the dead-code check lists every exempt command handler by name instead of by pattern.
- The bridge's `start_agent` lost two parameters no caller passed; the agent folder comes from `CTS_AGENT_DIR` or the install, as the menu entries use it. A missing agent now points at `cts install-menu` or the installer, which bring the prebuilt DLLs, instead of a `dotnet build`.
- One rule picks the IDE for every command that talks to the agent directly (`dialog`, `branch`, `checkout`, `commit`, `compare`, `sync`, `import`, `read-object`, `snapshooter` and the rest): the second copy of it is gone, and `cts dialog` without an agent now names the launch command like the others.
- `cts project compare` works again: it calls the snapshot-compare handler, compares snapshot objects by identity instead of by XML attribute names, and `--against` is optional (the newest snapshot in `.dump` is used). The project-level `__VisualizationStyle` alias is listed under `project_alias_nodes` instead of being reported as missing from the export.
- Repeated exports of an unchanged project are byte-identical even across a CODESYS restart: a view file whose only difference is the object timestamp or the per-session `VisuStyleDefaultImages` temp path keeps its previous bytes.
- Failures are no longer silently turned into normal results: an unreadable file counts as dirty, a partial project walk or half-read project refuses the patch, unparseable XML is not diffed, and visu, online-state and project-info read errors are reported with their cause.
- A second persistent variable list is refused before CODESYS is asked to create it (the IDE dialog used to block the daemon). A reused text object is no longer reported as created, and a refused import says why.
- Unchecking a derived view on the Project tab now turns it off for real. The save used to write only the checked projections, and an unmentioned projection falls back to the profile's `default_enabled`, so the view stayed exported and came back checked. The tab now writes an explicit `enabled: false` for a box that was switched off, drops the entry again when a box goes back to the profile's own answer, and leaves a projection or view kind the profile does not offer exactly as the project file had it — so a save that changed nothing leaves the format part of `cds-text-sync.json` byte-identical.
- A custom view root inside the sync folder is stored in `cds-text-sync.json` as a relative path (`views/st`), so a clone on another machine resolves it to its own folder. It used to be written back as the absolute path of the machine that saved it. A root outside the sync folder or on another drive stays absolute.
- Daemon settings: the range labels under the poll slider are no longer cut off, and the Permissions tab's "checked = blocked" note, which sat below the page edge, is shown above the list.
- The daemon config fails closed: a config that cannot be read no longer drops the deny list.
- A result the CLI never received (for example after a timeout) is kept and can be fetched with `last-result`; it is written as UTF-8, so non-ASCII names survive under IronPython.
- Manifest paths are stored with `/` on every host and read with either separator.
- An object's view path now follows its parent's exported name instead of the casing CODESYS records in the object's own `Path` array. A device under `Plc Logic` whose children's `Path` said `PLC Logic` was exported twice — `PLC_Stabur/PLC Logic/…` next to `PLC_Stabur/Plc Logic/…` — on a case-sensitive filesystem, and the IDE then reported that it could not normalize the path casing. An existing split heals on the next export.
- `cts docs --output` no longer collides with the global option; the analyzer dependency pins a version that exists; both `cts` script declarations point at the same entry.
- Internals: one module each for the `.st` projection format, the daemon command wire envelope and the `cds-text-sync.json` loader; the command registry is the single source for daemon commands; engine modules load under one package name; the IronPython compatibility gate covers the whole host and flags Python 3-only imports.
- Internals: the ST comment/string blanker is now one implementation in `cts_shared`, shared by the analyzer and the sync engine instead of three byte-identical copies.

**Fixed:**

- The quick installer checks for `git` as it does for Python (winget, the download page, or skip), and the README lists Git among the requirements; the installer guide no longer says "No Git required". The README quick start goes through Alt+Q. Messages and guides that sent users to Tools > Scripting > cds-text-sync name the menu CODESYS shows: Tools > Scripting > Scripts > P. It ends with the three steps in CODESYS: Project_directory, Project_daemon, Alt+Q.
- The analyzer's string blanker kept one space for an escaped quote (`''`) though it consumed two characters, shortening the text by a byte and shifting every later offset. It now preserves the length, so offsets into a blanked `.st` stay exact.
- `cts import` no longer loses a disk change it could not apply. A modified object with no text form (a `Task.xml`, for example) used to appear in no result category, and the manifest refresh then overwrote the disk copy with the project's. The import now re-compares afterwards and, if something did not apply, returns `rc=2`, `partial=true` and the `unapplied_objects` list, and leaves the manifest and the disk copies alone.
- One daemon per CODESYS process. Every Execute Script run builds a fresh IronPython runtime, so a second run used to start a second daemon beside the first. The daemon state now lives in the AppDomain with a generation counter: a re-run asks whether to replace the running daemon, the old generation stops its own timer, and a named mutex on the pipe name refuses a second CODESYS process that would fight for the same pipe.
- Online commands (`cts read`, `cts write`, watches) no longer fail with `Stack empty`. The scripting engine keeps a private stack of script contexts that only a running script fills; the daemon now keeps its script's context and pushes it for the duration of an online command, and releases the watches it created after each command, so a stale expression cannot poison the next call.
- `cts read-log` no longer fails with `Value cannot be null. Parameter name: category`. The category is resolved from the IDE's own list (by GUID or description), defaults to Build, and an unknown one is answered with the list of valid categories; `--category` selects it.
- `cts write NAME text` on a STRING variable is accepted: when CODESYS answers `is not a literal`, the value is requoted as an ST string literal (`$` and `'` escaped), and the reply says so (`string_literal`, `note`, `written_as`); the read-back is confirmed against the quoted literal, not against the bare word that was typed. A number the PLC prints with its type (`INT#0`) now matches the `0` that was written, so such a write is no longer reported as not confirmed. A wrong value for a numeric variable still fails with its own error.
- A POU, method or action the agent creates is Structured Text whatever language an Add Object dialog last chose on that PC (a fresh profile starts on CFC), so `cts import` no longer stops at `POUObject Implementation has no text` on a new colleague's machine.
- A device no longer counts as changed in the IDE because a new session numbered its parameter elements (`PositionId`, `EditorPositionId`, added to elements the project file saved without them): `cts compare` and `cts import` leave such a device alone.
- A device's own placeholder resolutions (which library each placeholder resolved to, rebuilt from the libraries installed on the PC) are no longer compared, so a PC without the same fieldbus packages does not show the device as changed. The export writes them as none (`<Null>`), as the IDE does for a device that resolved nothing, so a device file no longer changes in git when another PC exports it; an import of that file gets them back from the IDE at once.
- `cts compare`, `cts import`, `cts sync` and `cts commit` refuse while git has view files it could not merge, naming them; before, `cts sync` after a `git pull` that stopped at a conflict wrote the file with git's conflict markers into the IDE as the object's code.
- `cts export` keeps the indentation of a body's first line (it was cut, and `cts sync` right after an export wrote the body back as a change), and `cts sync`/`cts commit` write an IDE text in the export's form (no blank edge lines), so a file reads the same whichever command wrote it. The next export puts the lost indentation back in such files.
- On a PC that is not the project's owner, a Library Manager that differs in the IDE (a CODESYS installation without the same libraries, say) is no longer written to disk or committed by `cts sync`/`cts commit`, and `cts compare` counts it as unchanged; cts prints that only the owner changes the project's libraries.
- A save that fails after an import (`cts checkout`, `cts project update`; a dialog up in the IDE, say) is named on the output with what to run next, where the line only said `saved=false`; when a dialog is up in the IDE (CODESYS asks about the compiler version as a project from an older version loads), the output names it: the save finishes once it is answered.
- `cts verify --only build` asks the in-IDE agent whether the IDE answers, where it asked the daemon and skipped the build when no daemon ran; only the test stage still needs the daemon.
- The first check of an IDE session writes an IDE edit to disk even when it brings back a text the object had earlier: the IDE counts as behind the disk only when the object last changed in the IDE before the sync base took the file's current version, where a repeated edit was taken for a project closed without saving and left out.
- An action added in the IDE to a POU the disk already holds is no longer missed: `compare`, `sync` and the first check of an IDE session write it into the POU's file, and `import --force` deletes it (after keeping it on `refs/cts/overwritten`). Its kind came only from a parent new in the IDE as well.
- A project with a visualization no longer shows its visualization style (`__VisualizationStyle`) as changed in the IDE each time it is opened again: the style's default images, which CODESYS numbers anew in every session, compare by their content.
- The script overview (`docs/scripts.md`) describes the sync folder as it works since a project finds it by its id: it no longer says the path is stored in the project or that a relative path serves every machine, and it names the owner.
- `--target ide-<pid>` (and `CTS_TARGET`) chooses the IDE for `compare`, `import`, `export`, `sync`, `commit`, `checkout`, `branch` and the other commands that read the IDE's tree, and `--expect-project` is checked for them: with several IDEs open these went to the one whose sync folder holds the current folder or refused, and the refusal named a `--pid` option those commands do not have. `cts agent --help` no longer calls the agent experimental.
- `--json` output stays pure: the `[INFO] Timeout: ...` line is printed only in text mode and always to stderr, so stdout carries the payload and nothing else.
- The scripting-API check (`tools/check_script_api.py`, now part of `ci_product_checks.py`) compares every scripting call the bridge makes with a snapshot of the API generated from the CODESYS assemblies. It found `projects.close`, which does not exist; `cts project close` now reports that instead of raising `AttributeError`.

---

### Version 3.3.0 (2026-09-30)

**Multi-instance IDE support & Protocol v2:**

- **Targeted routing (`--target ide-<pid>` / `CTS_TARGET`):** Work with several CODESYS IDE instances and projects simultaneously behind a single `cts` CLI client. When multiple IDEs are running, `cts` resolves and addresses commands directly to the targeted process.
- **Protocol v2 handshake:** The reverse named pipe now uses a multi-instance handshake (`hello`, target selection, `release`). When no target is passed and multiple live daemons are discovered, `cts` refuses with an `ambiguous_target` error and prints ready-to-run `--target` commands.
- **Target errors & project guards:** Clean error reporting for `ambiguous_target`, `unknown_target`, and `no_project`. The `--expect-project NAME|PATH` option guards write operations from modifying the wrong project if switched in the IDE.
- **Instance metadata in results:** Every command output (JSON and text format) now carries the instance identity (`ide-<pid>`) and current active project name/path in metadata and footer lines.
- **Help discovery header:** `cts --help` now probes for live daemon instances and displays target status and project info right in the help banner.
- **Daemon UI target line & Copy button:** The daemon window displays a docked target panel (`IDE: ide-<pid> · <project>`) with a `Copy` button that generates `!cts --target ide-<pid> [--expect-project <name>] --help` for immediate pasting into agent sessions.

**Library projects:**

- **`cts build` on a `.library`:** a library has no application, so `build` used to stop with "No active application found to build". It now runs the library check (`check_all_pool_objects`) and reports errors and warnings in the usual build format.
- **`cts build --install`:** does what the IDE button "Save project and install into library repository" does. After a clean check it saves the project, writes the compiled library and installs it into the System repository, replacing an installed copy of the same version. Nothing is installed if the check reports errors, and the CLI prints the reason when the installation itself fails.

**Other changes:**

- Setting a project's sync folder is now one dialog with the answer already in it: a folder named after the project (`<project>-cts`) beside the `.project` file, stored as a relative path so a clone on another machine needs no reconfiguration. It replaces the two-step "browse or type" flow — the suggestion has to live in a text field, because a folder browser silently ignores a preselected folder that does not exist yet. Browsing to a folder inside the project is stored relative too; a path typed by hand is kept exactly as typed.
- Commands no longer dead-end on an unconfigured project. Any of them that needs a sync folder and finds none offers the setup dialog and then carries on with the answer, so the alphabetical script menu can be entered anywhere rather than only at `Project_directory`. Lookups that must not interrupt — the daemon, and diff files written mid-compare — stay silent as before.
- The first time a folder is configured, `Project_directory.py` continues into the options dialog. That is the only moment when the sync mode is still free: the manifest fixes it on first export. Cancelling there keeps the folder and the defaults.
- New project option **Advanced debug: also log IDE script messages**. With it on, everything an IDE action (import, export, compare) prints to the CODESYS Messages window is copied into `.dump/sync_debug.log` as `[script]` lines, together with the traceback of any unhandled exception. A failure after the engine step, such as a failed pre-import backup or patch apply, used to leave the log ending at "Applying changes from …" with the cause only in the Messages window. The option implies "Save detailed engine logs in .dump".
- Export no longer warns "Could not read existing manifest" on a Windows machine whose default encoding is cp1252 when object names contain non-ASCII text. The manifest is written as UTF-8, but one reader opened it with the platform default, failed to decode it, and export then carried on as if there were no previous manifest.
- The release archive no longer carries the documentation's demo GIFs. `git archive` builds the release asset, so `img/` was shipping 8.3 MB into every user's program folder — 64% of a 12.8 MB install that nothing at runtime reads. An install is now 4.6 MB unpacked (1.4 MB downloaded). The GIFs stay in the repository, so the docs render unchanged on GitHub; a copy of `readMe.md` opened locally from the install folder shows broken image placeholders instead.

---

[Older releases](docs/changelog-archive.md) — newest first.
