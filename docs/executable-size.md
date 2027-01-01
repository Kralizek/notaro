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

Linux x64, .NET SDK 11.0.101, medians of 15 alternating runs of `notaro run -- true` in a repository with one file. The numbers compare strategies; they are not a promise. For arm64, the executable went from 118.5 MB to 20.5 MB.

- Trimming removes the precompiled code of the framework, so everything is compiled at every start. That makes a hit, the most common operation, more than twice as slow. ReadyToRun brings the code back, and the size with it.
- Only trimming with compression is smaller than Native AOT, by 4 MB, and a hit takes 27 times as long.
- `OptimizationPreference=Size` saves another 0.4 MB. Removing exception messages or stack traces would save more, but diagnostics contain them.

## Constraints

- **Reflection.** `Spectre.Console.Cli` does not support trimming or ahead-of-time compilation officially. It and the `notaro` assembly are therefore kept whole, options are only `string` and `bool`, and the acceptance case `command_line_of_the_executable` uses every command and option of the published file. Look at this again when its version changes. Its warnings are the only accepted ones; all others fail the build.
- **glibc.** A native executable needs at least the glibc it was linked with. `publish-executable.sh` links with 2.27, the minimum of .NET 11 and of the executables before. The same acceptance case starts the file in Ubuntu 18.04.
- **Architectures.** The release job on x64 links both executables. Every scenario then runs on a machine of each architecture.
- **Debug symbols** are in a separate file, which a release does not contain. Stack traces have method names, but no line numbers.
