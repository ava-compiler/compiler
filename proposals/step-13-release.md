# Proposal: Documentation, cleanup, and the first release (step 13, part 7)

## What works today

Ava has to be built from the repository, which needs the .NET SDK. A trial on 2026-12-31 made two packages with `dotnet publish` and ran them with an empty environment, where .NET was not found:

| Package | Download | Result |
|---|---|---|
| Needs an installed .NET 10 | 1.7 MB | Did not start, and asked for .NET |
| Brings .NET along | 37 MB | Built and ran `Return42` and `Collections` |

Both packages need `as` and `cc` on the computer, because Ava makes programs with them. Ready-made code makes the packages start faster than what the repository builds.

## What needs no decision

- **`README.md` for users:** installing, a first program, and where to read more. How to build and test Ava itself moves to `CONTRIBUTING.md`.
- **`CHANGELOG.md`**, and a page about known limits: Linux on x86-64 only, long pauses with much live data, and what `LANGUAGE.md` lists under "Not available yet".
- **Clear errors** if `as` or `cc` is missing, with the names of the packages to install.
- **A script, `release.sh`**, that builds the package, unpacks it elsewhere, and there creates, builds, runs, and tests a project. It also runs the tests and `benchmarks/check.sh`.
- **Older Linux versions:** a program made here needs glibc 2.38 or newer. The C runtime will be built so that older versions work too, as far as that is possible without changing what it does.
- **`DESIGN.md`:** open points that are settled by now are removed.

## Questions for you

### 1. Which version is the first release?

**Recommended:** **0.1.0**, which is what `ava version` already says, called a preview. A version 1.0 promises that programs keep compiling. But everyday things are still missing, such as constants, `$"{x}"`, `?:`, default arguments, and square roots, and nobody else has written programs in Ava yet. What they find may need changes to the language.

**Alternative:** 1.0.0. Then the missing parts should come first, which is at least one more step.

### 2. Which package do people download?

**Recommended:** The one that brings .NET along, as `ava-0.1.0-linux-x64.tar.gz` with a file for checking the download (SHA-256). It is larger, but needs only `as` and `cc`. Installing means unpacking it and adding the folder to `PATH`.

**Alternative:** The small one, or both. Users would have to install .NET 10 first.

### 3. Where is it published?

The repository has no remote yet, so everything is only on this computer.

**Recommended:** GitHub, in a repository that you create. It holds the code, the release, and the reports of problems. GitHub Actions runs the tests for each change. I prepare everything, and you do the first push and publish the release, or tell me to.

**Alternative:** Only a tag and the package on this computer for now. Publishing can follow at any time.

### 4. What happens to the history when it is published?

Every commit has the name and e-mail address of its author, and publishing the repository shows both to everyone.

**Recommended:** Publish the whole history if you are fine with that. It explains why the code is as it is.

**Alternative:** Rewrite the commits before the first push, with an address that GitHub provides for this. That changes the IDs of all commits, so it is only easy before publishing.

### 5. What is cleaned up?

**Recommended:**

- Merge `step-13` into `main`, and tag it `v0.1.0`.
- Delete the branches whose changes are all in `step-13`: `step-6`, `step-7`, `step-8`, `step-10`, `step-11`, `step-12`, `step-12-integrate`, `step-12-measure`, and `step-12-mir`.
- Keep `opt-deadstores`, `step-12-abi`, and `step-12-registers` on this computer, because they have changes that are nowhere else, but do not publish them.
- Remove `DESIGN_ME.md`, the early list of parts of a compiler. `DESIGN.md` replaced it, and the history keeps it.

**Alternative:** Leave the branches and the file as they are, and only merge and tag.
