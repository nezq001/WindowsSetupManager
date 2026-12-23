# Read-only Windows x64 engine probe; reports only counts and elapsed times.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ('WSM-Engine-' + [guid]::NewGuid())
New-Item -Type Directory -Path $work | Out-Null
try {
    $source = Join-Path $work Probe.cs
    $binary = Join-Path $work Probe.exe
    @"
using System;
using System.Linq;
using System.Diagnostics;
using Wsm;
class ReadOnlyProbe {
    static int Main() {
        string[] sections = {"drivers","services","startup","network","apps","software","repair","diagnostics","storage","privacy","security","home"};
        foreach(var section in sections) {
            var timer=Stopwatch.StartNew();
            string report=SystemEngine.Read(section,true);
            if(string.IsNullOrWhiteSpace(report)) return 1;
            var lines=report.Split(new[]{Environment.NewLine},StringSplitOptions.None);
            var actions=SystemEngine.Actions(section,true);
            if(actions.Any(a=>string.IsNullOrWhiteSpace(a.Id)||string.IsNullOrWhiteSpace(a.Detail))) return 2;
            Console.WriteLine("{0,-12} {1,5} lines   {2,2} unavailable   {3} ms",section,lines.Length,lines.Count(l=>l.StartsWith("Unavailable")),timer.ElapsedMilliseconds);
        }
        try { SystemEngine.Read("home",true,new System.Threading.CancellationToken(true)); return 8; } catch(OperationCanceledException) {}
        try { SystemEngine.Run("not-permitted",true); return 3; } catch(ArgumentException) {}
        try { SystemEngine.ManagePackage("outside-allowlist","install",true); return 4; } catch(ArgumentException) {}
        try { SystemEngine.ManagePackage(SystemEngine.PackageIds[0],"unknown",true); return 5; } catch(ArgumentException) {}
        try { SystemEngine.Read("unknown",true); return 6; } catch(ArgumentException) {}
        try { SystemEngine.Run("skip.unknown",true); return 7; } catch(InvalidOperationException) {}
        return 0;
    }
}
"@ | Set-Content -LiteralPath $source -Encoding UTF8
    $files = (Get-ChildItem -LiteralPath (Join-Path $project engine) -Filter '*.cs').FullName
    & $compiler /nologo /platform:x64 "/out:$binary" /r:System.Management.dll /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll $files (Join-Path $project "core\ReleaseEngine.cs") $source
    if ($LASTEXITCODE -ne 0) { throw "Compiler exit code $LASTEXITCODE" }
    & $binary
    if ($LASTEXITCODE -ne 0) { throw "Probe exit code $LASTEXITCODE" }
}
finally {
    foreach ($item in @($source,$binary)) {
        if ($item -and (Test-Path -LiteralPath $item)) { Remove-Item -LiteralPath $item }
    }
    [IO.Directory]::Delete($work)
}
