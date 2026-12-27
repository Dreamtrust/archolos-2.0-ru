# Собирает Setup.exe в dist_v2\ (папки data и addons делаются отдельно, см. README.md)
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$conv = Get-ChildItem "$here\convert" | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }  # рецепты перекладки первой сборки
$conv += Get-ChildItem 'C:\Games\Archolos2_RU_build\addons_src\menu_*.mp3' | ForEach-Object { "/resource:$($_.FullName),$($_.Name)" }  # музыка окна (tools\music\music.py): внутри, иначе самообновление её не принесёт
$dist = 'C:\Games\Archolos2_RU_build\dist_v2'
New-Item -ItemType Directory -Force "$dist\bin" | Out-Null
& "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ `
  "/out:$dist\Setup.exe" "/win32manifest:$here\app.manifest" "/win32icon:C:\Games\Archolos2_RU_build\stage\System\km.ico" `
  "/resource:$here\art\back.jpg,back.jpg" "/resource:$here\files.txt,files.txt" "/resource:$here\extra.txt,extra.txt" $conv /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "$here\Setup.cs" "$here\Addons.cs" "$here\Pages.cs" "$here\Update.cs" "$here\Convert.cs" "$here\Voice.cs" "$here\Music.cs"
if ($LASTEXITCODE -ne 0) { exit 1 }
Copy-Item 'C:\Program Files\7-Zip\7z.exe', 'C:\Program Files\7-Zip\7z.dll' "$dist\bin" -Force
Copy-Item 'C:\Program Files\7-Zip\License.txt' "$dist\bin\7-Zip License.txt" -Force
Copy-Item 'C:\Games\Archolos2_RU_build\addons_src\menu.mp3' "$dist\bin" -Force
Copy-Item 'C:\Games\Archolos2_RU_build\stage_v2\Archolos2_RU\*.txt' $dist -Force -Exclude 'GothicMOD*', 'Third*', 'patch*'
Get-ChildItem $dist -Recurse -File | Select-Object Name, Length
