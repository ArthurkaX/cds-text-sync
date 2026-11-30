# Untangle what the tasks share

Use this when two tasks of one application reach the same globals. A task of higher priority interrupts a lower one in the middle of its cycle. A variable both write then loses one of the writes. A structure the reader copies while the writer is halfway through mixes old and new fields. An FB instance called from both runs twice in one cycle, or once on top of itself. None of this shows up in a build or in a simulation test: it shows up on the plant, now and then.

Everything here reads `project-view/` offline. No IDE and no PLC are needed until the change is imported.

## 1. See what is shared

```
cts analyze --rule CTS0102 --rule CTS0103 --rule CTS0104   (the hazards, each at its declaration)
cts diagram tasks                                          (the picture: tasks, GVLs, how many each writes and reads)
cts diagram tasks GVL_HMI                                  (one GVL, variable by variable)
cts diagram tasks MainTask                                 (what one task shares, and with whom)
```

- CTS0102: a global two tasks write. CTS0103: a structure, array or string one task writes and another reads. CTS0104: a program two tasks run, or a GVL's FB instance two tasks call.
- A finding names, per task, the code that makes the access: `'Fast' (FB_Log.Save) and 'Slow' (Slow)`. That code is what moves.
- A global every task only reads is not a hazard and is not drawn.

## 2. Let cts weigh the moves

```
cts diagram tasks --moves
```

Each line is a block, method, function or program that makes a hazard. The line says which task to run it in instead, and how many hazards that fixes and adds. For example: `move FB_Log.Save=TaskFast: fixes 2, adds 0; from TaskSlow (cyclic 20 ms, priority 2) to TaskFast (cyclic 10 ms, priority 1)`. Moves that add nothing come first. Among those, the most fixed come first, then the least code moved. A move that another one does with less code is left out.

cts weighs only hazards. You judge the rest from the rhythms the line prints:

- Code moved into a faster task runs more often and lengthens that task's cycle. Heavy code (string building, logging, a loop over an array) does not belong in a 1 ms task.
- Code moved into a slower task reacts later. A safety or motion signal does not belong in a 100 ms task.
- A block moves for every instance: `FB_Motor=TaskFast` means every FB_Motor runs in TaskFast. When only one instance should move, the call of that instance is what moves (step 4).
- The best move is often between two tasks of the same interval. Two 2 ms tasks at different priorities that share half their globals are one task in practice.

## 3. Draw the result before changing anything

```
cts diagram tasks --move FB_Log.Save=TaskFast
cts diagram tasks --move FB_Log.Save=TaskFast --move FB_Alarm=TaskFast
cts diagram tasks --move FB_Log.Save=TaskFast --moves          (what is left to do after it)
```

The picture shows both versions. What goes away is dotted and grey, what is new is thick. Changed counts read `(was writes 2)` and `2 hazards → 0`. The answer lists each hazard as `fixed:` or `new:`. Nothing in the project changes.

## 4. Make the change in the code

Pick the smallest change that makes one task the only writer:

- **Move the call.** Take the call of the block or method out of the program of one task and put it into the program of the other. Pass what it needs through variables that only one task writes.
- **Make one task the owner.** Only the owner writes the variable. Another task that wants it changed sets a request flag that only it writes, and the owner acts on the flag and clears its own acknowledge. Two flags, one writer each.
- **One instance per task.** An FB instance in a GVL that two tasks call becomes two instances, one in each task's program. Shared state goes through owned variables as above.
- **Copy whole, then flip.** For a structure that one task writes and another reads, the writer fills one of two copies and then writes a single index naming the copy that is ready. The reader reads the index first, then that copy.
- **Move a program.** A program runs in the tasks whose PouList names it, in their `.xml` under `Task Configuration`. To move it, cut its `<Single ...>` entry (the one holding its name) out of one task's PouList and paste it into the other's. For a program in two tasks, remove one entry. `cts import` carries the task objects. A task left with no program runs nothing: leave it, or delete it in the IDE.

When none of these fits, a lock (the semaphores of the SysSem library) serializes the access. A lock costs a wait in the fast task, so it is the last resort.

## 5. Check before and after

```
cts diagram tasks --since HEAD          (the change against the last commit: fixed and new hazards)
cts diagram tasks --since HEAD~1        (the same once the change is committed)
cts analyze --changed                   (the rules on what changed)
cts import --dry-run -> cts import -> cts build
```

`--since` takes any commit, branch or tag: the version from before the change. `--since main` on a branch shows what the whole branch did to the tasks. The work tree and git's index stay as they are. When the change is done, `cts diagram view` holds the Tasks tab for the engineer to look at, with each move drawn before and after.

## What it does not see

- Access through a pointer, a reference or a VAR_IN_OUT.
- Tasks of different applications. They never share memory, so they are never counted together.
- Timing. cts knows each task's interval and priority, but not how long its code runs.
