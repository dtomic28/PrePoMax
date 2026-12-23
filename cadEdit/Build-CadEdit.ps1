# Builds cadEdit.exe against the OpenCASCADE dlls vendored in ThirdParty\netgen and puts it beside them.
# OcctSource is a checkout of https://github.com/Open-Cascade-SAS/OCCT at tag V8_0_1; only its headers are used, the
# import libraries are made from the vendored dlls, so OpenCASCADE itself is not built.
param([Parameter(Mandatory = $true)][string]$OcctSource, [string]$WorkFolder = "$PSScriptRoot\build")
$ErrorActionPreference = 'Stop'
$netgen = Join-Path (Split-Path $PSScriptRoot) 'ThirdParty\netgen'
$inc = "$WorkFolder\inc"; $lib = "$WorkFolder\lib"
New-Item -ItemType Directory -Force $inc, $lib | Out-Null

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
cmd /c "`"$vs\VC\Auxiliary\Build\vcvars64.bat`" >nul && set" | ForEach-Object {
    if ($_ -match '^([^=]+)=(.*)$') { Set-Item -LiteralPath "env:$($Matches[1])" -Value $Matches[2] }
}

if (-not (Test-Path "$inc\Standard_Version.hxx")) {
    Get-ChildItem "$OcctSource\src" -Recurse -File -Include *.hxx, *.lxx, *.gxx, *.pxx, *.h |
        Where-Object FullName -notmatch '\\GTests\\' | Copy-Item -Destination $inc -Force
    (Get-Content "$OcctSource\adm\templates\Standard_Version.hxx.in" -Raw).Replace('@OCC_VERSION_MAJOR@', '8').
        Replace('@OCC_VERSION_MINOR@', '0').Replace('@OCC_VERSION_MAINTENANCE@', '1').
        Replace('@SET_OCC_VERSION_DEVELOPMENT@', '').Replace('@OCCT_VERSION_DATE@', '') |
        Set-Content "$inc\Standard_Version.hxx" -Encoding ascii
}
$toolkits = 'TKernel', 'TKMath', 'TKG2d', 'TKG3d', 'TKGeomBase', 'TKBRep', 'TKGeomAlgo', 'TKTopAlgo', 'TKPrim', 'TKBO',
            'TKBool', 'TKShHealing', 'TKFillet', 'TKOffset'
foreach ($toolkit in $toolkits) {
    if (Test-Path "$lib\$toolkit.lib") { continue }
    $names = & dumpbin /nologo /exports "$netgen\$toolkit.dll" |
        ForEach-Object { if ($_ -match '^\s+\d+\s+[0-9A-F]+\s+[0-9A-F]{8}\s+(\S+)') { "    $($Matches[1])" } }
    @("LIBRARY $toolkit", 'EXPORTS') + $names | Set-Content "$lib\$toolkit.def" -Encoding ascii
    & lib /nologo /machine:x64 "/def:$lib\$toolkit.def" "/out:$lib\$toolkit.lib" | Out-Null
    if ($LASTEXITCODE) { throw "No import library for $toolkit" }
}
& cl /nologo /utf-8 /std:c++17 /O2 /MD /EHsc /DNOMINMAX /DUNICODE /D_UNICODE /wd4996 "/I$inc" "$PSScriptRoot\cadEdit.cpp" `
    "/Fo$WorkFolder\" "/Fe$netgen\cadEdit.exe" /link /NOEXP /NOIMPLIB "/LIBPATH:$lib" ($toolkits | ForEach-Object { "$_.lib" })
if ($LASTEXITCODE) { throw 'cadEdit.exe was not built' }
