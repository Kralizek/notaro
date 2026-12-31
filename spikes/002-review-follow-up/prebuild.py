#!/usr/bin/env python3
"""Where can a source fingerprint be captured before `dotnet test` compiles anything? Throwaway, not product code.

Two test projects share Lib. A target edits Lib/U.cs right after Lib has compiled, so the tests run the old code while the
working tree holds the new code. Each capture point records the source value it sees; each test records the value it ran.
Evidence is false when the captures an integration compares are equal to each other but differ from the code that ran.
"""
import concurrent.futures, os, pathlib, re, shutil, subprocess, sys, tempfile
CAP = """<Project>
  <Target Name="_CapEntry" BeforeTargets="HOOKS"><WriteLinesToFile File="$(CapLog)/$(MSBuildProjectName).%s" Lines="$([System.IO.File]::ReadAllText('$(LibSource)'));$([System.Environment]::CommandLine)" /></Target>
%s</Project>"""
RUN = """  <Target Name="_CapRun" AfterTargets="ComputeRunArguments"><WriteLinesToFile File="$(CapLog)/$(MSBuildProjectName).run" Lines="$([System.IO.File]::ReadAllText('$(LibSource)'));$([System.Environment]::CommandLine)" Overwrite="true" /></Target>
  <Target Name="_Edit" AfterTargets="CoreCompile" Condition="'$(MSBuildProjectName)' == 'Lib' and '$(EditDuringBuild)' == 'true'"><WriteLinesToFile File="$(LibSource)" Lines="public static class U { public const string V = &quot;new&quot;%3B public static string X() => V%3B }" Overwrite="true" /></Target>
"""
VST = '<PackageReference Include="Microsoft.NET.Test.Sdk" Version="18.13.0" />'
MSTEST = '<PackageReference Include="MSTest.TestFramework" Version="4.5.3" /><PackageReference Include="MSTest.TestAdapter" Version="4.5.3" />'
XUNIT = '<PackageReference Include="xunit" Version="2.9.3" /><PackageReference Include="xunit.runner.visualstudio" Version="4.0.2" />'
HOOKS = "VSTest;_MTPBuild" if "--without-buildproject" in sys.argv else "BuildProject;VSTest;_MTPBuild"
CAP = CAP.replace("HOOKS", HOOKS)
def make(w, sdk, mtp, xunit, multi):
    w.mkdir(parents=True); (w / "log").mkdir()
    (w / "global.json").write_text('{"sdk":{"version":"%s"}%s}' % (sdk, ',"test":{"runner":"Microsoft.Testing.Platform"}' if mtp else ""))
    (w / "Directory.Build.props").write_text(f"<Project><PropertyGroup><CapLog>{w}/log</CapLog><LibSource>{w}/Lib/U.cs</LibSource></PropertyGroup></Project>")
    (w / "Directory.Build.targets").write_text(CAP % ("entry", RUN))
    (w / "Directory.Solution.targets").write_text((CAP % ("root", "")).replace("$(CapLog)", f"{w}/log").replace("$(LibSource)", f"{w}/Lib/U.cs"))
    (w / "Lib").mkdir(); (w / "Lib/Lib.csproj").write_text('<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>')
    (w / "Lib/U.cs").write_text('public static class U { public const string V = "old"; public static string X() => V; }\n')
    for t in ("T1", "T2"):
        (w / t).mkdir()
        (w / t / f"{t}.csproj").write_text(f'<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>{"<TargetFrameworks>net10.0</TargetFrameworks>" if multi else "<TargetFramework>net10.0</TargetFramework>"}<IsTestProject>true</IsTestProject>{"<OutputType>Exe</OutputType><EnableMSTestRunner>true</EnableMSTestRunner>" if mtp else ""}</PropertyGroup><ItemGroup>{"" if mtp else VST}{XUNIT if xunit else MSTEST}<ProjectReference Include="../Lib/Lib.csproj" /></ItemGroup></Project>')
        (w / t / "T.cs").write_text(f'public class C {{ [Xunit.Fact] public void Ran() => System.IO.File.WriteAllText("{w}/log/{t}.ran", U.X()); }}' if xunit else f'using Microsoft.VisualStudio.TestTools.UnitTesting; [assembly: DoNotParallelize] [TestClass] public class C {{ [TestMethod] public void Ran() => System.IO.File.WriteAllText("{w}/log/{t}.ran", U.X()); }}')
    (w / "S.slnx").write_text('<Solution><Project Path="Lib/Lib.csproj" /><Project Path="T1/T1.csproj" /><Project Path="T2/T2.csproj" /></Solution>')

def seen(w, name, last=False):
    p = w / "log" / name
    if not p.exists(): return "-", ""
    s = p.read_text()
    if name.endswith(".ran"): return s, ""
    s = [x for x in s.split("public static class") if x.strip()][-1 if last else 0]; m = re.search(r'"(old|new)"', s); return m.group(1), "server" if "nodemode:8" in s else "worker" if "nodemode:1" in s else "cli"
def case(root, sdk, mtp, target, extra, xunit=False):
    w = root / f"{sdk}-{'mtp' if mtp else 'xunit' if xunit else 'vstest'}-{target}{'-m1' if extra else ''}"; make(w, sdk, mtp, xunit, target == "multi")
    arg = "S.slnx" if target == "solution" else "T1/T1.csproj"; cmd = ["dotnet", "test"] + (["--solution" if target == "solution" else "--project"] if mtp else []) + [arg] + extra
    env = dict(os.environ, DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", EditDuringBuild="true")
    for k in ("DOTNET_CLI_USE_MSBUILD_SERVER", "MSBUILDDISABLENODEREUSE"): env.pop(k, None)
    r = subprocess.run(cmd, cwd=w, env=env, capture_output=True, text=True, timeout=240); out = []
    for t in ("T1", "T2") if target == "solution" else ("T1",):
        ran = seen(w, t + ".ran")[0]; begin, where = seen(w, t + (".run" if mtp else ".entry"), last=True); first, fw = seen(w, "S.slnx.root" if target == "solution" else t + ".entry")
        end = "new" if "new" in (w / "Lib/U.cs").read_text() else "old"
        verdict = lambda x: "no result" if ran == "-" or x == "-" else "FALSE" if x == end != ran else "rejected"
        out.append((sdk, ("MTP" if mtp else "VSTest") + (", xUnit" if xunit else ", MSTest"), " ".join(cmd[2:]) + (" (TargetFrameworks)" if target == "multi" else ""), t, r.returncode, ran, end, f"{begin} ({where})", verdict(begin), f"{first} ({fw})", verdict(first)))
    if r.returncode or any("no result" in o for o in out): out.append((r.stdout + r.stderr)[-1500:])
    return out
if __name__ == "__main__":
    root = pathlib.Path(tempfile.mkdtemp(prefix="prebuild-")); cases = [(s, m, t, e, x) for s in ("10.0.405", "11.0.100") for m, x in ((False, False), (False, True), (True, False)) for t, e in (("solution", []), ("solution", ["-m:1"]), ("project", []), ("multi", [])) if not (m and e)]
    print("| SDK | Platform | dotnet test ... | Project | Exit | Code that ran | Source at end | Seen at decision | Evidence | Seen by first hook | Evidence |\n|" + " --- |" * 11)
    with concurrent.futures.ThreadPoolExecutor(2) as ex:
        for rows in ex.map(lambda c: case(root, *c), cases):
            for x in rows: print("| " + " | ".join(map(str, x)) + " |" if isinstance(x, tuple) else x, flush=True)
    if "--keep" in sys.argv: print(root)
    else: shutil.rmtree(root)
