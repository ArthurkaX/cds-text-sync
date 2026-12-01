# Untangle the folders of a project

Use this when a project has grown so that nothing can be changed in one place. A fix in one block breaks something in a folder nobody looked at. A common folder knows one machine. Every station writes the same alarm flag. A program is three hundred lines of nested IFs. The build passes and the plant runs, but every change takes longer than the last.

Everything here reads `project-view/` offline. No IDE and no PLC are needed until the change is imported.

## 1. See what is tied

```
cts analyze --rule CTS0105 --rule CTS0106 --rule CTS0107   (the findings, each at its place)
cts diagram modules                                        (the picture: folders, and what each uses of another)
cts diagram modules Common                                 (one folder, object by object)
```

- CTS0105: code whose branches and loops, weighted by how deep they nest, score more than 100, in a body that nests at least 4 deep. A `CASE` counts once however many labels it has; what its arms hold counts one level deeper. The message gives the score, the lines of code and the depth.
- CTS0106: a global that four or more POUs assign. The message names them.
- CTS0107: two folders that use each other, one side only a few times. There is one finding per object on that side, naming its references and the move that cuts them: the object into another folder, what it uses into its own or into a folder of shared types, or what it uses handed in.
- A folder is the one right below its application, with all its subfolders. An object in the application itself belongs to no folder and ties no loop.
- A line counts calls, globals, program variables (`PRG_Main.fbAxis.Stop()` from another folder) and types once per object that uses them, as CTS0107 does, leaving out what is excluded from the build: `calls 2, globals 5, program variables 1, types 1`. A loop is red. In the picture of one folder, only the few references that close a loop are red: those are the ones to cut.

The limits are options of the rules (`limit`, `depth`, `writers`, `few`, `many`), set in `cds-text-sync.json` like any rule's: `cts guide commands` has the section on analyze.

## 2. Pick what to change first

- Start with the loops. A loop with one or two references on one side is usually one object in the wrong folder: the cheapest fix with the biggest effect.
- Then the globals written from many places. Each one is a bug that is hard to find when it happens.
- Leave hard-to-follow code to last, unless that code is where the next change goes. Rewrite only the block you have to touch.

## 3. Make the change in the code

- **Move the object.** When a block in one folder is used only by another folder, or knows that folder's machine, move its `.st` file into that folder. `cts import` moves the object in the IDE, within one application: it knows the object by its text, which left the old place and came to the new one, and the object keeps its identity. Move a file in an import of its own when its text changes a lot too.
- **Hand it in.** When a common block reaches for another folder's global, make that global an input (or a `VAR_IN_OUT` for a structure). The caller passes it. Give the input a name of its own (`rFactor` for `GVL_Line.rGain`): an input named like a global hides it (CTS0070).
- **One owner.** A global many POUs write gets one owner that writes it. The others write their own fault, request or command variable, and the owner combines them.
- **Split the code.** Return early instead of wrapping everything in an IF. Turn nested conditions into a `CASE` over a step. Move each step into a method or an action with a name.

Each rule's `cts analyze explain CTSxxxx` shows a bad and a good example.

## 4. Check before and after

```
cts diagram modules --since HEAD        (the change against the last commit: loops undone and new)
cts diagram modules --since HEAD~1      (the same once the change is committed)
cts analyze --changed                   (the rules on what changed)
cts import --dry-run -> cts import -> cts build
```

`--since` takes any commit, branch or tag: the version from before the change. `--since main` on a branch shows what the whole branch did to the folders. The work tree and git's index stay as they are. `cts diagram view` holds the Folders tab for the engineer to look at.

## What it does not see

- References through a pointer or an interface whose block is chosen at run time: only the declared type counts.
- Library code. Only the project's own objects are counted.
- Whether the folders mean anything. A project whose folders only order things for the eye has loops that cost nothing.
