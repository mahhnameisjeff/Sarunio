<#
Builds the zip that runs on any Windows 11 x64 PC: the app with its own .NET, what everyone needs to talk, and the
Visual C++ runtime. Models and optional parts are not in it; the first start offers them (starter/starter-models.json).
With Inno Setup 7 in tools/inno-setup it also builds an installer with the same files (installer.iss).

Needs tools/llama-server/vulkan, tools/silero-vad and tools/smart-turn, and Visual Studio with the C++ workload for the runtime files
Microsoft allows apps to ship.
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root\Directory.Build.props")).Project.PropertyGroup.Version
$artifacts = Join-Path $root 'artifacts'
$app = Join-Path $artifacts 'Sarunio'
$zip = Join-Path $artifacts "Sarunio-$version-win-x64.zip"
$setup = Join-Path $artifacts "Sarunio-$version-win-x64-setup.exe"

foreach ($needed in 'tools\llama-server\vulkan\llama-server.exe', 'tools\llama-server\vulkan\llama.exe', 'tools\silero-vad\silero_vad.onnx', 'tools\smart-turn\smart_turn.onnx') {
    if (-not (Test-Path "$root\$needed")) { throw "Missing: $needed. See the comment at the top of this script." }
}
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$studio = if (Test-Path $vswhere) { & $vswhere -latest -products * -property installationPath }
$redist = if ($studio) { Get-ChildItem "$studio\VC\Redist\MSVC\*\x64" -Directory | Where-Object { $_.Parent.Name -match '^\d' } | Sort-Object { [version]$_.Parent.Name } | Select-Object -Last 1 }
if (-not $redist) { throw 'The Visual C++ runtime was not found. Install Visual Studio with the C++ workload.' }
$runtime = Get-ChildItem "$redist\*.CRT\*.dll", "$redist\*.OpenMP\*.dll"

if (Test-Path "$app\data") { throw "$app was used as an app and holds a data folder. Move it somewhere else first." }
if (Test-Path $app) { Remove-Item $app -Recurse -Force }
$zip, $setup | Where-Object { Test-Path $_ } | Remove-Item
dotnet publish "$root\src\Sarunio.App" -c Release -r win-x64 --self-contained true -o $app -p:SatelliteResourceLanguages=en -p:DebugType=none --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }

# Whisper brings its files for every kind of PC.
Get-ChildItem "$app\runtimes" -Directory -Recurse | Where-Object { $_.Name -match '^(win-arm64|win-x86|linux|osx|macos|android|ios)' } | Remove-Item -Recurse

# How Kokoro voices say a text is a program of its own, because it is under the GPL. Built as one file that needs no .NET,
# with its source next to it. The tools for that look for vswhere.exe in the PATH.
$program = "$app\kokoro-pronunciation"
Remove-Item $program -Recurse
$env:PATH += ";$(Split-Path $vswhere)"
dotnet publish "$root\src\KokoroPronunciation" -c Release -r win-x64 --self-contained true -o $program -p:PublishAot=true -p:DebugType=none --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The program kokoro-pronunciation could not be built.' }

# Drawing is a program of its own too, so that the app survives the engine. The engine is an optional part, which the app
# downloads when the user wants it.
Remove-Item "$app\sarunio-drawing" -Recurse
dotnet publish "$root\src\Sarunio.Drawing" -c Release -r win-x64 --self-contained true -o "$app\sarunio-drawing" -p:PublishAot=true -p:DebugType=none --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The program sarunio-drawing could not be built.' }

# What games talk to: the same engines without a window, next to the app, so that both have the same files and the same data.
# Only what the app does not have is added. .NET alone has a small stand-in for WindowsBase.dll, and with that no window opens.
$games = Join-Path $artifacts 'games'
if (Test-Path $games) { Remove-Item $games -Recurse -Force }
dotnet publish "$root\src\Sarunio.Host" -c Release -r win-x64 --self-contained true -o $games -p:SatelliteResourceLanguages=en -p:DebugType=none --nologo -v quiet
if ($LASTEXITCODE -ne 0) { throw 'The program for games could not be built.' }
foreach ($file in Get-ChildItem $games -File) {
    $same = "$app\$($file.Name)"
    if (-not (Test-Path $same)) { Copy-Item $file.FullName $same }
    elseif ($file.Name -ne 'WindowsBase.dll' -and (Get-FileHash $same).Hash -ne (Get-FileHash $file.FullName).Hash) { throw "The app and the program for games need a different $($file.Name)." }
}
Remove-Item $games -Recurse -Force

# Import libraries are only for building programs.
Get-ChildItem $app -Recurse -Include *.lib, *.pdb | Remove-Item
$runtime | Copy-Item -Destination $app

# For libraries in a subfolder, Windows looks there and in System32, but not in the folder of the app.
Get-ChildItem "$app\runtimes" -Recurse -Filter whisper.dll | ForEach-Object { $runtime | Copy-Item -Destination $_.DirectoryName }
$target = New-Item -ItemType Directory "$app\tools\llama-server\vulkan"
Get-ChildItem "$root\tools\llama-server\vulkan" -File | Where-Object { $_.Extension -ne '.exe' -or $_.Name -eq 'llama-server.exe' } | Copy-Item -Destination $target

# A program looks for these next to itself, not next to the one that started it.
$runtime | Copy-Item -Destination $target
Copy-Item "$root\tools\silero-vad" "$app\tools\silero-vad" -Recurse
Copy-Item "$root\tools\smart-turn" "$app\tools\smart-turn" -Recurse
Copy-Item "$root\starter" "$app\starter" -Recurse
Copy-Item "$root\LICENSE" "$app\LICENSE.txt"

# Licences: what each package says about itself, and the texts that come with it. The folder licenses next to this script
# has what packages leave out: "<package>-..." for one of them, and the usual text of a licence for all others.
$licenses = New-Item -ItemType Directory "$app\licenses"
$texts = "$PSScriptRoot\licenses"

# Only what is really in the zip. Not every package with files in it is in Sarunio.deps.json, so this looks at the files.
$files = @{}
Get-ChildItem $app -Recurse -File | ForEach-Object { $files["$($_.Name)/$($_.Length)"] = $true }
$cache = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { "$env:USERPROFILE\.nuget\packages" }
if (Get-ChildItem $app -Recurse -Filter MisakiSharp.dll) { throw 'MisakiSharp has work under the GPL in it. It belongs into kokoro-pronunciation only.' }
$packages = @('Sarunio.App', 'Sarunio.Host' | ForEach-Object { (Get-Content "$root\src\$_\obj\project.assets.json" -Raw | ConvertFrom-Json).libraries.PSObject.Properties } | Where-Object { $_.Value.type -eq 'package' } | Sort-Object Name -Unique) +
    @((Get-Content "$app\Sarunio.deps.json" -Raw | ConvertFrom-Json).libraries.PSObject.Properties | Where-Object { $_.Value.type -eq 'runtimepack' })
$list = foreach ($package in $packages) {
    $id, $number = ($package.Name -replace '^runtimepack\.').Split('/')
    $folder = "$cache\$($id.ToLowerInvariant())\$number"
    if (-not (Get-ChildItem $folder -Recurse -File -Filter *.dll | Where-Object { $files["$($_.Name)/$($_.Length)"] })) { continue }

    $about = ([xml](Get-Content "$folder\$($id.ToLowerInvariant()).nuspec" -Raw)).package.metadata
    $kind = if ($about.license.type -eq 'expression') { $about.license.'#text' }
    $page = if ($about.repository.commit) { "$($about.repository.url -replace '\.git$')/tree/$($about.repository.commit)" } else { $about.projectUrl }
    $found = @(Get-ChildItem $folder -File | Where-Object { $_.Name -match 'licen|notice' })
    $found | ForEach-Object { Copy-Item $_.FullName "$licenses\$id-$($_.Name)" }
    $added = @(Get-ChildItem $texts -File -Filter "$id-*")
    $added | Copy-Item -Destination $licenses

    if (-not (($found + $added).Name -match "^($([regex]::Escape($id))-)?licen")) {
        # A licence nobody has looked at yet may ask for more than its text, or not go together with the one of Sarunio.
        if (-not $kind -or -not (Test-Path "$texts\$kind.txt")) { throw "$id $number is under the licence $(if ($kind) { $kind } else { $about.licenseUrl }). Read it, then put its text into scripts\licenses." }
        $copyright = if ($about.copyright) { $about.copyright } else { "Copyright (c) $($about.authors)" }
        "$id $number", $page, $copyright, '', (Get-Content "$texts\$kind.txt" -Raw) | Set-Content "$licenses\$id-LICENSE.txt" -Encoding utf8
    }
    '{0,-46} {1,-12} {2,-24} {3}' -f $id, $number, $(if ($kind) { $kind } else { 'see its text' }), $page
}

# No code of KokoroSharp is in the zip, but its voice files are.
$kokoro = ([xml](Get-Content "$root\Directory.Packages.props")).SelectSingleNode("//PackageVersion[@Include='KokoroSharp']").Version
Copy-Item "$texts\KokoroSharp-LICENSE.txt" $licenses

# The GPL wants the source next to the program, or a clear word on where it is.
$source = New-Item -ItemType Directory "$program\source"
Copy-Item "$root\src\KokoroPronunciation\LICENSE.txt", "$root\src\KokoroPronunciation\NOTICE.txt", "$texts\Apache-2.0.txt" $program
Copy-Item "$licenses\Microsoft.NETCore.App.Runtime.win-x64-*" $program
Copy-Item "$root\src\KokoroPronunciation\*" $source -Include *.cs, *.csproj, *.txt
Copy-Item "$root\Directory.Build.props", "$root\Directory.Packages.props" $source
$number = @((Get-Content "$root\src\KokoroPronunciation\obj\project.assets.json" -Raw | ConvertFrom-Json).libraries.PSObject.Properties.Name) -match '^MisakiSharp/' -replace '.*/'
$misaki = ([xml](Get-Content "$cache\misakisharp\$number\misakisharp.nuspec" -Raw)).package.metadata.repository
if (-not $misaki.commit) { throw 'MisakiSharp does not say where its source is.' }
@"
The source of kokoro-pronunciation, all of it under the licence in LICENSE.txt. To build it with the .NET 10 SDK and the C++
tools of Visual Studio:

dotnet publish -c Release -r win-x64 --self-contained true -p:PublishAot=true

The source of MisakiSharp $number, with its tables and the scripts that made them:
$($misaki.url -replace '\.git$')/tree/$($misaki.commit)
"@ | Set-Content "$source\README.txt" -Encoding utf8

# llama.exe itself is not in the zip, but it can print the licence of llama.cpp and of all that is built into it.
$shown = Start-Process "$root\tools\llama-server\vulkan\llama.exe" 'licenses' -RedirectStandardOutput "$licenses\llama.cpp.txt" -NoNewWindow -Wait -PassThru
if ($shown.ExitCode -ne 0 -or (Get-Item "$licenses\llama.cpp.txt").Length -eq 0) { throw 'llama.exe did not show its licences.' }

@"
Sarunio contains work by others, under these licences. The texts are in the folder licenses, unless another place is named.

llama.cpp b13368 (llama-server)                MIT, https://github.com/ggml-org/llama.cpp/tree/b13368, with the licences of what is built into it
whisper.cpp (in Whisper.net.Runtime)           MIT, https://github.com/ggml-org/whisper.cpp
Eigen (in Microsoft.ML.OnnxRuntime)            MPL 2.0, source at https://gitlab.com/libeigen/eigen
$('{0,-46}' -f "KokoroSharp $kokoro") MIT, https://github.com/Lyrcaxis/KokoroSharp: Kokoro voices as files, and how long texts are cut
Kokoro voices                                  Apache 2.0, text in kokoro-voices. They learned from many recordings, among them
                                               Koniwa (tnc), CC BY 3.0, https://github.com/koniwa/koniwa, and
                                               SIWIS, CC BY 4.0, https://datashare.ed.ac.uk/handle/10283/2353
Silero VAD 6.3                                 MIT, text in tools\silero-vad
Smart Turn v3.2                                BSD 2-Clause, text in tools\smart-turn
Some words that Sarunio looks out for          CC BY 4.0, a selection from the List of Dirty, Naughty, Obscene, and Otherwise Bad Words,
                                               https://github.com/LDNOOBW/List-of-Dirty-Naughty-Obscene-and-Otherwise-Bad-Words
Microsoft Visual C++ runtime                   Microsoft, https://visualstudio.microsoft.com/license-terms/

Libraries, each with the page of its source:

$($list -join "`r`n")

Libraries under the LGPL are used unchanged, each in a DLL file of its own. You may change such a library and put your own
version in place of the file, and take Sarunio apart to find out why the two do not work together.

The folder kokoro-pronunciation has a program of its own, which knows how Kokoro voices say a text. It is under the GNU
General Public License, version 3, with its text, its notices and its source in that folder. Sarunio only starts it and
exchanges lines of text with it. The ban on selling Sarunio does not count for this program.

Optional parts come from their makers when you choose them, and bring their own licences.
"@ | Set-Content "$app\THIRD-PARTY.txt" -Encoding utf8

@'
Sarunio: talk with characters that run on your own PC.

1. Put this folder where you want to keep it, for example in Documents. Not in "Program Files", because it saves
   its models and conversations next to the app.
2. Start Sarunio.exe. Windows may warn that it does not know the app: choose "More info", then "Run anyway".
3. The app looks whether your PC is ready, asks what you want, and downloads it. It says what each thing is for. You can
   also choose model files you already have.
4. Hold the round button or the Space bar and talk, or type.

After step 3 nothing uses the internet. You can move or copy the whole folder at any time.

Games that talk with your characters start Sarunio.Host.exe by themselves. Close Sarunio before you play one.

To update to a new version: close Sarunio and unpack the new zip into a new folder, not over this one. Move the folders "data"
and "models" from here into the new folder. If you have added optional parts, also move those folders from "tools" here that the
new "tools" does not have. When everything is there, delete this folder. New versions are at
https://github.com/mahhnameisjeff/Sarunio/releases/latest

Your characters, conversations and settings are in the folder "data". If something goes wrong, the file crash.log in it says
what happened.

Needs Windows 11 (x64). A microphone is needed to speak; without one you can type. A graphics card with 6 GB or more makes the answers quick.
'@ | Set-Content "$app\README.txt" -Encoding utf8

# The .NET archive classes handle files of this size well; Compress-Archive does not.
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($app, $zip, 'Optimal', $true)
$size = (Get-ChildItem $app -Recurse -File | Measure-Object Length -Sum).Sum
'{0}: {1:N0} MB, unpacked {2:N0} MB' -f $zip, ((Get-Item $zip).Length / 1MB), ($size / 1MB)

$compiler = "$root\tools\inno-setup\ISCC.exe"
if (Test-Path $compiler) {
    # The mark that makes the app save in the user's own folder instead of next to the program (AppFolders.cs).
    @'
Sarunio was put here by its installer. Because of this file it saves nothing in this folder, but in your own:
%LocalAppData%\Sarunio. Please leave the file here.
'@ | Set-Content "$app\installed.txt" -Encoding utf8

    @'
Sarunio: talk with characters that run on your own PC.

1. Start Sarunio from the Start menu.
2. The app looks whether your PC is ready, asks what you want, and downloads it. It says what each thing is for. You can
   also choose model files you already have.
3. Hold the round button or the Space bar and talk, or type.

After step 2 nothing uses the internet.
Games that talk with your characters start Sarunio.Host.exe by themselves. Close Sarunio before you play one.
Your characters, conversations, settings and models are in %LocalAppData%\Sarunio, apart from the program. If something
goes wrong, the file data\crash.log there says what happened.
With "Protect my files" on, only Sarunio opens your characters, pictures and conversations there. It is in the settings of
Sarunio, under Privacy. Write down the recovery key shown there: it opens them on another PC or after Windows was installed again.
To remove Sarunio, open the Windows settings, then Apps, Installed apps. You are asked whether to keep what is yours.

Needs Windows 11 (x64). A microphone is needed to speak; without one you can type. A graphics card with 6 GB or more makes the answers quick.
'@ | Set-Content "$app\README.txt" -Encoding utf8

    # The last picture in the icon is the largest, and a PNG already (make-icon.py).
    $icon = [IO.File]::ReadAllBytes("$root\src\Sarunio.App\Assets\sarunio.ico")
    $entry = 6 + 16 * ([BitConverter]::ToUInt16($icon, 4) - 1)
    $picture = Join-Path $artifacts 'installer.png'
    [IO.File]::WriteAllBytes($picture, [byte[]] $icon[[BitConverter]::ToInt32($icon, $entry + 12)..($icon.Length - 1)])

    & $compiler /Qp "/DAppVersion=$version" "/DAppFolder=$app" "/DPicture=$picture" "/O$artifacts" "$PSScriptRoot\installer.iss"
    $result = $LASTEXITCODE
    Remove-Item $picture
    if ($result -ne 0) { throw 'The installer could not be built.' }
    '{0}: {1:N0} MB' -f $setup, ((Get-Item $setup).Length / 1MB)
}
else { 'No installer: Inno Setup is not in tools\inno-setup.' }
Remove-Item $app -Recurse -Force
