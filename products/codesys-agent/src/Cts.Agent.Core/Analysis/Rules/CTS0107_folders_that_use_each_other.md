---
title: Folders that use each other
related: [CTS0105, CTS0106]
---

## What it is

Two folders of one application whose code refers to each other, where one
side does so only a few times (option `few`, 3 by default) and the other
many times (option `many`, 10 by default). A folder here is the one right
below the application, with all its subfolders; an object in the application
itself belongs to no folder. A reference is a call, a global variable used,
or a type a variable is declared with, extended or implemented; each counts
once per object that makes it. A global variable list declaring a variable
of another folder's type only stores that folder's data and ties nothing.

The finding is on each of the few references: the ones that close the loop.

## Why it is dangerous

When two folders use each other, neither can be understood, tested, copied
into another project or changed alone: they are one tangle that only looks
like two parts. Usually one object sits in the wrong folder, or a general
block learned something about one machine. A few references against many
point at exactly that object.

## Example

With few set to 1 and many to 2:

```st bad 1
// cts:option few=1
// cts:option many=2
FUNCTION F_Scale : REAL
// cts:folder Common
VAR_INPUT
    nRaw : INT;
END_VAR
IMPLEMENTATION
F_Scale := INT_TO_REAL(nRaw) * rGain; // cts:here
FUNCTION_BLOCK FB_Conveyor
// cts:folder Conveyor
VAR
    rSpeed, rLoad : REAL;
END_VAR
IMPLEMENTATION
rSpeed := F_Scale(1);
rLoad := F_Limit(rSpeed);
VAR_GLOBAL
// cts:folder Conveyor
    rGain : REAL;
END_VAR
FUNCTION F_Limit : REAL
// cts:folder Common
VAR_INPUT
    rIn : REAL;
END_VAR
IMPLEMENTATION
F_Limit := rIn;
```

```st good
// cts:option few=1
// cts:option many=2
FUNCTION F_Scale : REAL
// cts:folder Common
VAR_INPUT
    nRaw : INT;
    rGain : REAL;
END_VAR
IMPLEMENTATION
F_Scale := INT_TO_REAL(nRaw) * rGain;
FUNCTION_BLOCK FB_Conveyor
// cts:folder Conveyor
VAR
    rSpeed, rLoad, rGain : REAL;
END_VAR
IMPLEMENTATION
rSpeed := F_Scale(1, rGain);
rLoad := F_Limit(rSpeed);
FUNCTION F_Limit : REAL
// cts:folder Common
VAR_INPUT
    rIn : REAL;
END_VAR
IMPLEMENTATION
F_Limit := rIn;
```

## When ignoring is legitimate

- The folders are only an order for the eye and the project never splits
  along them.
- Two folders are halves of one part by design, kept apart for size.

## How to fix

`cts diagram modules` draws every folder and what ties them; a loop is red.
Then, for the few references:

- Move the object that refers into the other folder, when that is where it
  belongs (a block that knows one machine is not a common one).
- Move what it refers to into its folder, when only it uses that.
- Hand in what it needs through an input or a `VAR_IN_OUT` instead of
  reaching for another folder's global or calling another folder's code.

`cts diagram modules --since REF` shows afterwards which loops are gone.
