# Executable size

Why the executable is compiled ahead of time, and what the alternatives cost. Measured for [#38](https://github.com/Kralizek/notaro/issues/38).

| Strategy | Executable | Archive | `version` | Warm `run` | Forced `run` | Peak memory, warm `run` |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Self-contained single file, as before | 108.5 MB | 48.0 MB | 101 ms | 341 ms | 488 ms | 59 MB |
| Without symbols | 108.4 MB | 48.1 MB | | | | |
| Compressed | 54.4 MB | 48.3 MB | 189 ms | 477 ms | 626 ms | 92 MB |
| Trimmed, only assemblies that opt in | 34.2 MB | 14.1 MB | 258 ms | 770 ms | 1091 ms | 42 MB |
| Trimmed | 23.5 MB | 9.8 MB | 246 ms | 748 ms | 1156 ms | 41 MB |
| Trimmed, compressed | 15.8 MB | 9.9 MB | 274 ms | 800 ms | 1159 ms | 42 MB |
| Trimmed, ReadyToRun | 55.4 MB | 23.5 MB | 50 ms | 183 ms | 258 ms | 47 MB |
| Trimmed, ReadyToRun, compressed | 29.4 MB | 23.5 MB | 169 ms | 247 ms | 365 ms | 74 MB |
| **Native AOT** | **19.9 MB** | **9.0 MB** | **10 ms** | **30 ms** | **51 ms** | **25 MB** |

Linux x64, .NET SDK 11.0.101, medians of 15 alternating runs of `notaro run -- true` in a repository with one file. The numbers compare strategies; they are not a promise. For arm64, the executable went from 118.5 MB to 20.5 MB. Those for Windows x64 and macOS arm64 have 20.7 MB and 18.7 MB.

- Trimming removes the precompiled code of the framework, so everything is compiled at every start. That makes a hit, the most common operation, more than twice as slow. ReadyToRun brings the code back, and the size with it.
- Only trimming with compression is smaller than Native AOT, by 4 MB, and a hit takes 27 times as long.
- `OptimizationPreference=Size` saves another 0.4 MB. Removing exception messages or stack traces would save more, but diagnostics contain them.

## Constraints

- **Reflection.** `Spectre.Console.Cli` does not support trimming or ahead-of-time compilation officially. It and the `notaro` assembly are therefore kept whole, options are only `string` and `bool`, and the acceptance case `command_line_of_the_executable` uses every command and option of the published file. Look at this again when its version changes. Its warnings are the only accepted ones; all others fail the build.
- **Platforms.** Each executable is linked on a runner of its own system and architecture.
- **Debug symbols** are in a separate file, which a release does not contain. Stack traces have method names, but no line numbers.

## macOS

The .NET SDK decides the oldest macOS, currently 14. `command_line_of_the_executable` fails when that changes. Then update this section, `docs/installation.md`, `features/notaro/install.sh`, `docs/design/distribution.md`, the expected version in the acceptance case and `CHANGELOG.md` together. A change of the installer also needs a new [version of the feature](releasing.md#the-dev-container-feature).

## glibc

The executables for Linux need **glibc 2.34 or later**: Ubuntu 22.04, Debian 12, RHEL 9 and newer versions. Before, when they contained the .NET runtime, it was 2.27. On an older system, the loader refuses to start them with an error such as `version 'GLIBC_2.34' not found`.

A native executable requires what the image that links it provides. `executable.sh` runs on `ubuntu-24.04` and `ubuntu-24.04-arm` in `artifacts.yml`. Linking with the older glibc of the .NET build images would support more distributions, but needs Docker and several gigabytes of images, and was not considered worth it.

Another image, also a new version behind the same label, can raise the requirement without any change of code. `command_line_of_the_executable` starts the file in AlmaLinux 9, which has glibc 2.34, and fails then. In that case, or to change the image on purpose:

1. Read the requirement of both files: `objdump -T notaro | grep -o 'GLIBC_[0-9.]*' | sort -uV | tail -1`.
2. Decide whether losing distributions is acceptable.
3. Update this section, `docs/installation.md`, `features/notaro/README.md`, `features/notaro/install.sh`, `docs/design/distribution.md`, the image and message in the acceptance case and `CHANGELOG.md` together.
