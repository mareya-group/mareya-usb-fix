# Test de bout en bout sur Windows : simule une infection « virus raccourci »
# (inoffensive) sur un faux lecteur, lance Mareya USB Fix et vérifie le résultat.
#
#   pwsh tests/simulate-infection.ps1 -Exe chemin\MareyaUSBFix.exe
#
# À lancer en administrateur. Utilisé par l'intégration continue GitHub Actions.

param(
    [Parameter(Mandatory = $true)][string]$Exe,
    [string]$Letter = "T"
)

$ErrorActionPreference = "Stop"
$failures = [System.Collections.Generic.List[string]]::new()
function Check([bool]$condition, [string]$message) {
    if ($condition) { Write-Host "  OK    $message" -ForegroundColor Green }
    else { Write-Host "  ÉCHEC $message" -ForegroundColor Red; $failures.Add($message) }
}
function IsHidden($path) {
    $a = (Get-Item -LiteralPath $path -Force).Attributes
    return ($a -band [IO.FileAttributes]::Hidden) -or ($a -band [IO.FileAttributes]::System)
}
function NewShortcut($path, $target, $arguments) {
    $shell = New-Object -ComObject WScript.Shell
    $s = $shell.CreateShortcut($path)
    $s.TargetPath = $target
    $s.Arguments = $arguments
    $s.Save()
}

$Exe = (Resolve-Path $Exe).Path
$backing = Join-Path $env:RUNNER_TEMP "fake-usb"
if (-not $env:RUNNER_TEMP) { $backing = Join-Path $env:TEMP "fake-usb" }
Remove-Item $backing -Recurse -Force -ErrorAction SilentlyContinue
New-Item -ItemType Directory $backing | Out-Null
subst "$($Letter):" /D 2>$null | Out-Null
subst "$($Letter):" $backing
$root = "$($Letter):\"

Write-Host "== Préparation d'une clé infectée simulée sur $root"

# Fichiers de l'utilisateur
New-Item -ItemType Directory "$root\Documents", "$root\Photos", "$root\Projet" | Out-Null
Set-Content "$root\Documents\rapport.txt" "Rapport annuel"
Set-Content "$root\Photos\photo1.jpg" "image"
Set-Content "$root\notes.txt" "mes notes"
Set-Content "$root\Projet\app.js" "console.log('projet légitime');"   # script légitime, visible : à conserver
Set-Content "$root\Photos\desktop.ini" "[.ShellClassInfo]"
attrib +h +s "$root\Photos\desktop.ini"
NewShortcut "$root\Lien bloc-notes.lnk" "C:\Windows\notepad.exe" ""          # raccourci légitime : à conserver
# installateurs de l'utilisateur, cachés par le virus (cas réel « SETUPS ») : ne doivent JAMAIS être supprimés
New-Item -ItemType Directory "$root\Installateurs" | Out-Null
Set-Content "$root\Installateurs\setup1.exe" "installateur 1"
Set-Content "$root\Installateurs\setup2.exe" "installateur 2"
attrib +h +s "$root\Installateurs\setup1.exe"
attrib +h +s "$root\Installateurs"
Set-Content "$root\outil.exe" "programme de l'utilisateur"

# --- Infection simulée ---
# 1. le virus cache les fichiers de l'utilisateur
attrib +h +s "$root\Documents"
attrib +h +s "$root\Photos"
attrib +h +s "$root\notes.txt"
attrib +h +s "$root\outil.exe"
# 2. un script caché (inoffensif)
Set-Content "$root\x8f2k.vbe" "' faux virus de test"
attrib +h +s "$root\x8f2k.vbe"
# 3. des raccourcis piégés à la place des dossiers
$payload = '/c start wscript /e:VBScript.Encode x8f2k.vbe & start explorer {0} & exit'
NewShortcut "$root\Documents.lnk" "C:\Windows\System32\cmd.exe" ($payload -f "Documents")
NewShortcut "$root\Photos.lnk" "C:\Windows\System32\cmd.exe" ($payload -f "Photos")
NewShortcut "$root\notes.txt.lnk" "C:\Windows\System32\cmd.exe" ($payload -f "notes.txt")
# 4. autorun.inf
Set-Content "$root\autorun.inf" "[autorun]`r`nopen=wscript x8f2k.vbe"
attrib +h +s "$root\autorun.inf"
# 5. dossier caché du virus
New-Item -ItemType Directory "$root\WindowsServices" | Out-Null
Set-Content "$root\WindowsServices\helper.vbs" "' test"
Set-Content "$root\WindowsServices\installer.vbs" "' test"
attrib +h +s "$root\WindowsServices"
# 6. dossier « sans nom » (espace insécable) contenant des fichiers de l'utilisateur
$blank = [string][char]0x00A0
New-Item -ItemType Directory -Path "$root$blank" | Out-Null
Set-Content -LiteralPath "$root$blank\secret.txt" "fichier déplacé par le virus"
attrib +h +s "$root$blank\secret.txt"
Set-Content -LiteralPath "$root$blank\notes.txt" "autre version des notes"   # même nom qu'un fichier de la racine
New-Item -ItemType Directory -Path "$root$blank\Vacances" | Out-Null
Set-Content -LiteralPath "$root$blank\Vacances\plage.jpg" "image"
attrib +h +s "$root$blank\Vacances"
# variante réelle : le virus a infecté plusieurs fois et emboîté « Files are hidden by Trojan »
$wrap1 = "$root$blank\Files are hidden by Trojan"
$wrap2 = "$wrap1\Files are hidden by Trojan"
New-Item -ItemType Directory -Path "$wrap2\Profond" | Out-Null
Set-Content -LiteralPath "$wrap2\Profond\doc.txt" "fichier très profond"
Set-Content -LiteralPath "$wrap1\Pilotes.zip" "zip"
# dossier protégé (cas réel « SETUPS ») : appartient à SYSTEM, refus explicite pour les Administrateurs
New-Item -ItemType Directory -Path "$wrap2\SETUPS" | Out-Null
Set-Content -LiteralPath "$wrap2\SETUPS\setup.exe" "installateur"
icacls "$wrap2\SETUPS\setup.exe" /setowner *S-1-5-18 /C /Q | Out-Null
icacls "$wrap2\SETUPS\setup.exe" /inheritance:r /grant:r *S-1-5-18:F /C /Q | Out-Null
icacls "$wrap2\SETUPS" /setowner *S-1-5-18 /C /Q | Out-Null
icacls "$wrap2\SETUPS" /inheritance:r /grant:r *S-1-5-18:F /C /Q | Out-Null
icacls "$wrap2\SETUPS" /deny *S-1-5-32-544:F /C /Q | Out-Null
foreach ($w in $wrap1, $wrap2) {
    Set-Content -LiteralPath "$w\AUTORUN_.INF" "[autorun]"
    Set-Content -LiteralPath "$w\desktop.ini" "[.ShellClassInfo]"
}
attrib +h +s "$root$blank"
# variante : nom fait d'espaces ordinaires (Windows les supprime des chemins normaux)
# (PowerShell supprime lui aussi les espaces finaux : on passe directement par .NET avec \\?\)
$spaces = "   "
$spacesDir = "\\?\$root$spaces"
[IO.Directory]::CreateDirectory($spacesDir) | Out-Null
[IO.File]::WriteAllText("$spacesDir\rapport-espaces.txt", "dans le dossier aux espaces")
[IO.File]::SetAttributes($spacesDir, [IO.FileAttributes]'Directory, Hidden, System')
Check ([IO.Directory]::Exists($spacesDir)) "(préparation) dossier aux espaces ordinaires créé"

# --- Infection simulée de l'ordinateur ---
$appData = [Environment]::GetFolderPath("ApplicationData")
$evilRun = Join-Path $appData "mareya-test-run.vbs"
$evilTask = Join-Path $appData "mareya-test-task.vbs"
$evilSleep = Join-Path $appData "mareya-test-sleep.vbs"
$startup = [Environment]::GetFolderPath("Startup")
$evilStartup = Join-Path $startup "mareya-test-startup.vbs"
Set-Content $evilRun "' test"
Set-Content $evilTask "' test"
Set-Content $evilSleep "WScript.Sleep 600000"
New-Item -ItemType Directory $startup -Force | Out-Null
Set-Content $evilStartup "' test"
# (New-Item -Force effacerait les valeurs d'une clé existante : on ne la crée que si elle manque)
if (-not (Test-Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run")) {
    New-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" | Out-Null
}
New-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MareyaTestVirus" `
    -Value "wscript.exe //B `"$evilRun`"" -PropertyType String -Force | Out-Null
schtasks /Create /TN "MareyaTestVirusTask" /TR "wscript.exe //B `"$evilTask`"" /SC ONLOGON /F | Out-Null
if (-not (Test-Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System")) {
    New-Item -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System" -Force | Out-Null
}
New-ItemProperty -Path "HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System" -Name "DisableTaskMgr" -Value 1 -PropertyType DWord -Force | Out-Null
# éléments légitimes : signalés, mais jamais retirés d'office
$legitBat = Join-Path $startup "mareya-test-legitime.bat"
Set-Content $legitBat "net use Z: \\serveur\partage"
$legitDir = Join-Path $env:ProgramFiles "MareyaTestLegitime"
New-Item -ItemType Directory $legitDir -Force | Out-Null
Set-Content "$legitDir\maj.vbs" "' logiciel installé"
schtasks /Create /TN "MareyaTestLegitime" /TR "wscript.exe //B `"$legitDir\maj.vbs`"" /SC ONLOGON /F | Out-Null
$proc = Start-Process wscript.exe -ArgumentList "//B `"$evilSleep`"" -PassThru
Start-Sleep -Seconds 2

Write-Host "== Analyse seule (ne doit rien modifier)"
$scanLog = Join-Path $backing "..\scan.log"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/system", "/log", "`"$scanLog`"" -Wait -PassThru
Get-Content $scanLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -ge 10) "l'analyse détecte l'infection (code $($p.ExitCode))"
Check (IsHidden "$root\Documents") "l'analyse seule ne modifie rien"

Write-Host "== Réparation"
$repairLog = Join-Path $backing "..\repair.log"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/system", "/repair", "/vaccinate", "/log", "`"$repairLog`"" -Wait -PassThru
Get-Content $repairLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "plus aucun élément malveillant après réparation (code $($p.ExitCode))"

Write-Host "== Vérifications : clé"
Check ((Test-Path "$root\Installateurs\setup1.exe") -and (Test-Path "$root\Installateurs\setup2.exe")) "dossier caché d'installateurs (.exe) conservé"
Check (-not (IsHidden "$root\Installateurs")) "dossier d'installateurs réaffiché"
Check (Test-Path "$root\outil.exe") "programme caché non lancé par un raccourci conservé"
$q = "$root\Quarantaine Mareya USB Fix"
Check (Test-Path -LiteralPath $q) "éléments retirés placés en quarantaine (rien n'est supprimé définitivement)"
Check (@(Get-ChildItem -LiteralPath $q -Recurse -Force -Filter "x8f2k.vbe.quarantaine").Count -eq 1) "script du virus restaurable depuis la quarantaine"
Check (-not (IsHidden "$root\Documents")) "dossier Documents de nouveau visible"
Check (-not (IsHidden "$root\Photos")) "dossier Photos de nouveau visible"
Check (-not (IsHidden "$root\notes.txt")) "fichier notes.txt de nouveau visible"
Check ((Get-Content "$root\Documents\rapport.txt") -eq "Rapport annuel") "contenu des fichiers intact"
Check (-not (Test-Path "$root\Documents.lnk")) "raccourci piégé Documents.lnk supprimé"
Check (-not (Test-Path "$root\Photos.lnk")) "raccourci piégé Photos.lnk supprimé"
Check (-not (Test-Path "$root\notes.txt.lnk")) "raccourci piégé notes.txt.lnk supprimé"
Check (-not (Test-Path "$root\x8f2k.vbe")) "script caché supprimé"
Check (-not (Test-Path "$root\WindowsServices")) "dossier du virus supprimé"
Check (Test-Path -LiteralPath "$root\secret.txt") "fichiers du dossier sans nom remis à la racine"
Check (-not (IsHidden "$root\secret.txt")) "fichiers remis à la racine visibles"
Check ((Test-Path "$root\Vacances\plage.jpg") -and -not (IsHidden "$root\Vacances")) "sous-dossier remis à la racine et visible"
Check ((Get-Content "$root\notes.txt") -eq "mes notes") "fichier existant non écrasé"
Check ((Get-Content "$root\notes (2).txt") -eq "autre version des notes") "doublon remis sous le nom « notes (2).txt »"
Check (-not (Test-Path -LiteralPath "$root$blank")) "dossier sans nom du virus supprimé"
Check (Test-Path "$root\Profond\doc.txt") "emballages « Files are hidden by Trojan » imbriqués : fichiers profonds remis à la racine"
Check (Test-Path "$root\Pilotes.zip") "fichiers du premier emballage remis à la racine"
Check ([IO.Directory]::Exists("$root\SETUPS")) "dossier protégé SETUPS remis à la racine après reprise de propriété"
Check (-not (Test-Path "$root\Files are hidden by Trojan")) "aucun emballage « Files are hidden by Trojan » laissé"
Check (-not (Test-Path "$root\AUTORUN_.INF")) "déchets du virus (AUTORUN_.INF) non remis à la racine"
Check (Test-Path "$root\rapport-espaces.txt") "dossier aux espaces ordinaires : fichiers remis à la racine"
Check (-not [IO.Directory]::Exists($spacesDir)) "dossier aux espaces ordinaires supprimé"
Check (-not (Get-ChildItem -LiteralPath $root -Force | Where-Object { $_.Name -like '* (2)*' -and $_.Name -ne 'notes (2).txt' })) "aucun élément de la racine renommé « (2) » par erreur"
Check (-not (Test-Path -LiteralPath "$root\Fichiers récupérés")) "pas de dossier « Fichiers récupérés » laissé"
$walked = (Select-String -Path $scanLog -Pattern '(\d+) éléments parcourus').Matches[0].Groups[1].Value -as [int]
Check ($walked -lt 40) "la clé n'est parcourue qu'une fois ($walked éléments)"
Check (Test-Path "$root\Projet\app.js") "script légitime visible conservé"
Check (Test-Path "$root\Lien bloc-notes.lnk") "raccourci légitime conservé"
Check (IsHidden "$root\Photos\desktop.ini") "desktop.ini laissé caché"
Check ((Test-Path "$root\autorun.inf" -PathType Container)) "clé vaccinée (dossier autorun.inf protégé)"

Write-Host "== Dossier « Fichiers récupérés » laissé par une ancienne version"
New-Item -ItemType Directory "$root\Fichiers récupérés" | Out-Null
Set-Content "$root\Fichiers récupérés\ancien.txt" "ancien"
New-Item -ItemType Directory "$root\Fichiers récupérés\Musique\Album" | Out-Null   # sous-dossiers (cas réel)
Set-Content "$root\Fichiers récupérés\Musique\Album\titre.mp3" "son"
New-Item -ItemType Directory "$root\`$RECYCLE.BIN" | Out-Null   # Corbeille rendue visible
$oldLog = Join-Path $backing "..\old.log"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/repair", "/log", "`"$oldLog`"" -Wait -PassThru
Get-Content $oldLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "réparation réussie (code $($p.ExitCode))"
Check ((Test-Path "$root\ancien.txt") -and -not (Test-Path "$root\Fichiers récupérés")) "fichiers de « Fichiers récupérés » remis à la racine, dossier supprimé"
Check (Test-Path "$root\Musique\Album\titre.mp3") "sous-dossiers de « Fichiers récupérés » remis à la racine"
Check (IsHidden "$root\`$RECYCLE.BIN") "Corbeille de Windows recachée"

Write-Host "== Fichier ouvert pendant la réparation"
New-Item -ItemType Directory "$root\Fichiers récupérés" | Out-Null
Set-Content "$root\Fichiers récupérés\libre.txt" "libre"
Set-Content "$root\Fichiers récupérés\ouvert.txt" "ouvert"
$lock = [IO.File]::Open("$root\Fichiers récupérés\ouvert.txt", 'Open', 'Read', 'None')
$lockLog = Join-Path $backing "..\lock.log"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/repair", "/log", "`"$lockLog`"" -Wait -PassThru
Get-Content $lockLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -ne 0) "le fichier bloqué est signalé (code $($p.ExitCode))"
Check (Test-Path "$root\libre.txt") "les autres fichiers sont quand même remis à leur place"
Check (Select-String -Path $lockLog -Pattern 'ouvert.txt' -Quiet) "le journal nomme le fichier bloqué"
$lock.Close()
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/repair", "/log", "`"$lockLog`"" -Wait -PassThru
Check ($p.ExitCode -eq 0) "une fois le fichier fermé, la réparation se termine (code $($p.ExitCode))"
Check ((Test-Path "$root\ouvert.txt") -and -not (Test-Path "$root\Fichiers récupérés")) "fichier remis et dossier supprimé"

Write-Host "== Disque propre avec des fichiers que Windows garde cachés"
Set-Content "$root\pagefile.sys" "x"
attrib +h +s "$root\pagefile.sys"
New-Item -ItemType Directory "$root\`$Windows.~BT" | Out-Null
attrib +h +s "$root\`$Windows.~BT"
New-Item -ItemType Directory "$root\Projet\.git" | Out-Null
attrib +h "$root\Projet\.git"
$cleanLog = Join-Path $backing "..\clean.log"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/log", "`"$cleanLog`"" -Wait -PassThru
Get-Content $cleanLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "aucun faux virus signalé sur un disque propre (code $($p.ExitCode))"
Check (-not (Select-String -Path $cleanLog -Pattern 'Fichiers cachés' -Quiet)) "fichiers système et .git non proposés au réaffichage"

Write-Host "== Dossiers found.000 de Windows (protégés, propriété du système)"
foreach ($n in "found.000", "found.000 (2)") {
    New-Item -ItemType Directory "$root\$n\dir0000.chk\AadRecoveryPasswordDelete" | Out-Null
    Set-Content "$root\$n\FILE0000.CHK" "fragment"
    Set-Content "$root\$n\dir0000.chk\AadRecoveryPasswordDelete\data.bin" "x"
    attrib +h +s "$root\$n"
    # comme sur un vrai disque : chaque niveau appartient à SYSTEM et les Administrateurs n'ont aucun droit
    # (cas réel : dossier de « System Volume Information » récupéré par chkdsk)
    foreach ($sub in "$root\$n\dir0000.chk\AadRecoveryPasswordDelete\data.bin", "$root\$n\dir0000.chk\AadRecoveryPasswordDelete",
                     "$root\$n\dir0000.chk", "$root\$n\FILE0000.CHK", "$root\$n") {
        icacls $sub /setowner *S-1-5-18 /C /Q | Out-Null
        icacls $sub /inheritance:r /grant:r *S-1-5-18:F /C /Q | Out-Null
        icacls $sub /deny *S-1-5-32-544:F /C /Q | Out-Null   # refus explicite pour les Administrateurs
    }
}
New-Item -ItemType Directory "$root\found.009\x" | Out-Null       # copie jetable pour vérifier la difficulté
icacls "$root\found.009\x" /deny *S-1-5-32-544:F /C /Q | Out-Null
icacls "$root\found.009" /deny *S-1-5-32-544:F /C /Q | Out-Null
cmd /c rd /s /q "\\?\$($root)found.009" 2>$null
Write-Host "    (info) rd /s /q sur un dossier protégé : $(if (Test-Path "$root\found.009") { 'refusé, comme chez l''utilisateur' } else { 'réussi sur cette machine' })"
$foundLog = Join-Path $backing "..\found.log"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/log", "`"$foundLog`"" -Wait -PassThru
Check ($p.ExitCode -eq 0) "found.000 n'est pas compté comme virus (code $($p.ExitCode))"
Check ((Select-String -Path $foundLog -Pattern '\[SUSPECT\] Dossier Windows' -AllMatches).Matches.Count -ge 2) "les dossiers found sont proposés, non cochés"
Check (IsHidden "$root\found.000") "found.000 n'est pas réaffiché"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/repair", "/all", "/log", "`"$foundLog`"" -Wait -PassThru
Get-Content $foundLog | Select-String "found" | ForEach-Object { Write-Host "    $_" }
Check (-not (Test-Path "$root\found.000") -and -not (Test-Path "$root\found.000 (2)") -and -not (Test-Path "$root\found.009")) "dossiers found protégés supprimés quand on les coche"

Write-Host "== Quarantaine : rapport et restauration"
Check (@(Get-ChildItem -LiteralPath "$root\Quarantaine Mareya USB Fix" -Filter "rapport*.txt").Count -ge 1) "rapport de réparation enregistré"
$restoreLog = Join-Path $backing "..\restore.log"
$p = Start-Process $Exe -ArgumentList "/restore", $root, "/log", "`"$restoreLog`"" -Wait -PassThru
Get-Content $restoreLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "restauration sans erreur (code $($p.ExitCode))"
Check (Test-Path "$root\x8f2k.vbe") "fichier restauré à son emplacement d'origine, avec son vrai nom"
Check (Test-Path "$root\WindowsServices\helper.vbs") "dossier restauré avec son contenu"
Check (Test-Path "$root\Documents.lnk") "raccourci restauré"
$p = Start-Process $Exe -ArgumentList "/scan", $root, "/repair" -Wait -PassThru
$box = "$root\Quarantaine Mareya USB Fix"
Check (@(Get-ChildItem -LiteralPath $box -Recurse -Force -Filter "*.quarantaine").Count -ge 1) "(préparation) quarantaine de nouveau remplie"
$p = Start-Process $Exe -ArgumentList "/quarantine-delete", $root, "/log", "`"$restoreLog`"" -Wait -PassThru
Get-Content $restoreLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0 -and @(Get-ChildItem -LiteralPath $box -Recurse -Force -Filter "*.quarantaine").Count -eq 0) "quarantaine vidée sur demande"
Check (@(Get-ChildItem -LiteralPath $box -Filter "rapport*.txt").Count -ge 1) "les rapports de réparation sont conservés"

Write-Host "== Diagnostic : santé du disque (lecture seule)"
$healthLog = Join-Path $backing "..\health.log"
$p = Start-Process $Exe -ArgumentList "/health", "C:\", "/log", "`"$healthLog`"" -Wait -PassThru
Get-Content $healthLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "diagnostic de santé sans erreur (code $($p.ExitCode))"
Check (Select-String -Path $healthLog -Pattern '^Verdict : ' -Quiet) "un verdict de santé est donné"
Check (Select-String -Path $healthLog -Pattern 'Modèle' -Quiet) "l'identité du disque est lue"
Check (Select-String -Path $healthLog -Pattern '^Santé : ' -Quiet) "le pourcentage de santé (ou « inconnue ») est donné"
$selfLog = Join-Path $backing "..\selftest.log"
$p = Start-Process $Exe -ArgumentList "/selftest", "/log", "`"$selfLog`"" -Wait -PassThru
Get-Content $selfLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "calcul du pourcentage de santé juste sur 10 cas connus (code $($p.ExitCode))"

Write-Host "== Fiche PC"
$pcLog = Join-Path $backing "..\pcinfo.log"
$p = Start-Process $Exe -ArgumentList "/pcinfo", "/log", "`"$pcLog`"" -Wait -PassThru
Get-Content $pcLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "fiche PC lue : processeur et mémoire (code $($p.ExitCode))"
Check (Select-String -Path $pcLog -Pattern '^Windows : Windows' -Quiet) "version de Windows lue"
Check (Select-String -Path $pcLog -Pattern '^Contrôle Pilotes : ' -Quiet) "contrôle des pilotes fait"
$p = Start-Process $Exe -ArgumentList "/win11", "/log", "`"$pcLog.win11`"" -Wait -PassThru
Get-Content "$pcLog.win11" | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "contrôle Windows 11 sans erreur"
Check (Select-String -Path $pcLog -Pattern '^Contrôle Verrou entreprise : ' -Quiet) "contrôle du verrou entreprise fait"

Write-Host "== Endurance (40 s)"
$stLog = Join-Path $backing "..\stress.log"
$p = Start-Process $Exe -ArgumentList "/stress", "40", "/log", "`"$stLog`"" -Wait -PassThru
Get-Content $stLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "endurance : aucune erreur de calcul ni de mémoire (code $($p.ExitCode))"
Check (Select-String -Path $stLog -Pattern 'Mo réservés pour le test' -Quiet) "endurance : mémoire testée"

Write-Host "== Batterie"
$batLog = Join-Path $backing "..\battery.log"
$p = Start-Process $Exe -ArgumentList "/battery", "/log", "`"$batLog`"" -Wait -PassThru
Get-Content $batLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0 -or $p.ExitCode -eq 2) "lecture de la batterie sans erreur (code $($p.ExitCode) : 0 = lue, 2 = pas de batterie)"
Check (Select-String -Path $batLog -Pattern 'Ordinateur' -Quiet) "modèle de l'ordinateur lu"
$cls = Get-CimClass -Namespace root/wmi -ClassName BatteryStatus -ErrorAction SilentlyContinue
if ($cls) { foreach ($n in "Active", "PowerOnline", "Charging", "Discharging", "RemainingCapacity", "DischargeRate", "Voltage") { Check ($cls.CimClassProperties.Name -contains $n) "mesure « $n » connue de Windows" } }
else { Write-Host "  (mesures de batterie absentes de cette machine)" }
$bj = Join-Path $env:ProgramData "MareyaUSBFix\test-batterie.txt"
# un test de batterie interrompu : « il y a 3 jours » = avant le démarrage de Windows, donc le PC s'est éteint
function FakeCut([string[]]$samples, [datetime]$when) {
    New-Item -ItemType Directory (Split-Path $bj) -Force | Out-Null
    [IO.File]::WriteAllLines($bj, @("$($when.ToUniversalTime().Ticks);50000;50000") + $samples)
    (Get-Item $bj).LastWriteTime = $when
}
function BatteryLog { $p = Start-Process $Exe -ArgumentList "/battery", "/log", "`"$batLog`"" -Wait -PassThru; $t = Get-Content $batLog -Raw; Write-Host "    $(($t -split "`r?`n")[0])"; return $t }
FakeCut @() (Get-Date).AddDays(-3)
Check ((BatteryLog) -match "n'alimente pas l'ordinateur") "coupure dès le débranchement du chargeur reconnue"
FakeCut @("0;99.5;24000;12600;.", "2;99.4;24000;10700;.", "4;99.3;24") (Get-Date).AddDays(-3)
Check ((BatteryLog) -match "annonçait encore 99 %") "coupure à 99 % reconnue, ligne incomplète ignorée"
Check (-not (Test-Path $bj) -and (BatteryLog) -notmatch "coupure") "résultat annoncé une seule fois"
FakeCut @("0;99.5;24000;12600;.") (Get-Date)
Check ((BatteryLog) -notmatch "coupure") "logiciel simplement fermé : pas de fausse alerte"

Write-Host "== Diagnostic : test d'authenticité sur un vrai disque virtuel (VHD de 300 Mo)"
$vhd = [IO.Path]::GetFullPath((Join-Path $backing "..\capacite.vhdx"))   # diskpart exige un chemin complet
Remove-Item $vhd -Force -ErrorAction SilentlyContinue
$dp = Join-Path $backing "..\diskpart.txt"
@"
create vdisk file="$vhd" maximum=300 type=expandable
attach vdisk
create partition primary size=230
create partition primary size=40
select partition 1
format fs=ntfs quick label=TESTCAP
assign letter=V
"@ | Set-Content -Encoding ascii $dp
diskpart /s $dp | ForEach-Object { Write-Host "    diskpart> $_" }
for ($i = 0; $i -lt 20 -and -not (Test-Path "V:\"); $i++) { Start-Sleep -Milliseconds 500 }
Check (Test-Path "V:\") "(préparation) disque virtuel V: monté"
Set-Content "V:\mon-document.txt" "document personnel"
$hash = (Get-FileHash "V:\mon-document.txt").Hash
$capLog = Join-Path $backing "..\captest.log"
$p = Start-Process $Exe -ArgumentList "/captest", "V:\", "/log", "`"$capLog`"" -Wait -PassThru
Get-Content $capLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "disque authentique reconnu comme tel (code $($p.ExitCode))"
Check (Select-String -Path $capLog -Pattern 'AUTHENTIQUE' -Quiet) "verdict « AUTHENTIQUE » affiché"
Check (Select-String -Path $capLog -Pattern 'écriture [0-9]' -Quiet) "vitesses réelles mesurées"
Check (-not (Test-Path "V:\Mareya Test Capacite")) "fichiers de test supprimés à la fin"
Check ((Get-FileHash "V:\mon-document.txt").Hash -eq $hash) "fichier personnel intact"
$p = Start-Process $Exe -ArgumentList "/captest", "V:\", "/speed", "/log", "`"$capLog`"" -Wait -PassThru
Check ($p.ExitCode -eq 0) "test de vitesse rapide sans erreur (code $($p.ExitCode))"
$p = Start-Process $Exe -ArgumentList "/captest", "C:\", "/limit", "1", "/log", "`"$capLog`"" -Wait -PassThru
Check ($p.ExitCode -eq -1) "test d'authenticité refusé sur le disque de Windows"

Write-Host "== Diagnostic : test RAPIDE d'authenticité (blocs témoins)"
$quickLog = Join-Path $backing "..\quicktest.log"
$p = Start-Process $Exe -ArgumentList "/captest", "V:\", "/quick", "/log", "`"$quickLog`"" -Wait -PassThru
Get-Content $quickLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "test rapide : disque authentique reconnu (NTFS, code $($p.ExitCode))"
Check (Select-String -Path $quickLog -Pattern 'AUTHENTIQUE \(test rapide\)' -Quiet) "test rapide : verdict « AUTHENTIQUE (test rapide) »"
Check (Select-String -Path $quickLog -Pattern 'blocs témoins' -Quiet) "test rapide : blocs témoins répartis"
Check (-not (Test-Path "V:\Mareya Test Capacite")) "test rapide : fichier de test supprimé"
Check ((Get-FileHash "V:\mon-document.txt").Hash -eq $hash) "test rapide : fichier personnel intact"
fsutil file createnew "V:\occupe.bin" 110000000 | Out-Null
$p = Start-Process $Exe -ArgumentList "/captest", "V:\", "/quick", "/log", "`"$quickLog`"" -Wait -PassThru
Get-Content $quickLog | Select-String "test rapide" | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0 -and (Select-String -Path $quickLog -Pattern 'AUCUNE ERREUR sur' -Quiet) -and -not (Select-String -Path $quickLog -Pattern 'AUTHENTIQUE' -CaseSensitive -Quiet)) "disque à moitié plein : pas de verdict « AUTHENTIQUE » abusif"
Remove-Item "V:\occupe.bin" -Force
Write-Host "== Effacement définitif (sur le disque virtuel)"
"données confidentielles" | Set-Content "V:\secret.txt"
$wipeLog = Join-Path $backing "..\wipe.log"
$p = Start-Process $Exe -ArgumentList "/wipe", "V:\", "/log", "`"$wipeLog`"" -Wait -PassThru
Get-Content $wipeLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "effacement réussi (code $($p.ExitCode))"
Start-Sleep -Seconds 2
Check (-not (Test-Path "V:\secret.txt")) "effacement : l'ancien fichier a disparu"
Check (-not (Test-Path "V:\Mareya Test Capacite")) "effacement : aucun fichier de remplissage laissé"
Check (Select-String -Path $wipeLog -Pattern 'Méthode = Formatage' -Quiet) "certificat d'effacement rempli"
$left = Select-String -Path $wipeLog -Pattern 'restant non écrasé : (\d+) Kio'
Check ($left -and [int]$left.Matches[0].Groups[1].Value -le 1024) "effacement : tout l'espace libre est écrasé (reste au plus 1 Mio)"
Check (Select-String -Path $wipeLog -Pattern 'Autres partitions = 1 \(non effacées\)' -Quiet) "certificat : l'autre partition du disque est signalée comme non effacée"
$p = Start-Process $Exe -ArgumentList "/wipe", "C:\", "/log", "`"$wipeLog`"" -Wait -PassThru
Check ($p.ExitCode -eq -1) "effacement refusé sur le disque de Windows"
"x" | Set-Content "V:\mon-document.txt"
$hash = (Get-FileHash "V:\mon-document.txt").Hash

foreach ($fs in @("exfat", "fat32")) {
@"
select vdisk file="$vhd"
select partition 1
format fs=$fs quick label=TESTCAP
"@ | Set-Content -Encoding ascii $dp
    diskpart /s $dp | Out-Null
    Start-Sleep -Seconds 2
    $p = Start-Process $Exe -ArgumentList "/captest", "V:\", "/quick", "/log", "`"$quickLog`"" -Wait -PassThru
    Get-Content $quickLog | ForEach-Object { Write-Host "    [$fs] $_" }
    Write-Host "    [$fs] code de sortie : $($p.ExitCode)"
    Check ($p.ExitCode -eq 0 -or (Select-String -Path $quickLog -Pattern 'NTFS' -Quiet)) "test rapide en $fs : réussi, ou message clair (formater en NTFS / test complet)"
    Check (-not (Test-Path "V:\Mareya Test Capacite")) "test rapide en $fs : rien laissé sur le disque"
}
Write-Host "== Récupération de fichiers supprimés par Windows"
Add-Type -AssemblyName System.Drawing, Microsoft.VisualBasic
$lib = [IO.Path]::GetFullPath((Join-Path $backing "..\recup-source"))
New-Item -ItemType Directory $lib -Force | Out-Null
$rnd = New-Object Random 7
foreach ($n in 1..3) {   # de vraies photos, toutes différentes
    $bmp = New-Object Drawing.Bitmap 500, 400
    foreach ($k in 1..4000) { $bmp.SetPixel($rnd.Next(500), $rnd.Next(400), [Drawing.Color]::FromArgb($rnd.Next(256), $rnd.Next(256), $rnd.Next(256))) }
    $bmp.Save("$lib\photo$n.jpg", [Drawing.Imaging.ImageFormat]::Jpeg); $bmp.Dispose()
}
Set-Content "$lib\Comptabilité été.txt" (1..20000 | ForEach-Object { "ligne $_ $($rnd.Next())" })
Compress-Archive "$lib\*.txt" "$lib\dossier.zip"
Set-Content "$lib\petit mot.txt" "note courte"
$wanted = @{}; Get-ChildItem $lib -File | ForEach-Object { $wanted[$_.Name] = (Get-FileHash $_.FullName).Hash }
function Recover([string]$name, [string[]]$more) {
    $out = [IO.Path]::GetFullPath((Join-Path $backing "..\recup-$name")); $log = "$out.log"
    $p = Start-Process $Exe -ArgumentList (@("/recover", "V:\", "`"$out`"", "/log", "`"$log`"") + $more) -Wait -PassThru
    Get-Content $log | ForEach-Object { Write-Host "    [$name] $_" }
    Check ($p.ExitCode -eq 0) "[$name] recherche et récupération sans erreur (code $($p.ExitCode))"
    $got = @{}; Get-ChildItem $out -File -Recurse -ErrorAction SilentlyContinue | ForEach-Object { $got[(Get-FileHash -LiteralPath $_.FullName).Hash] = $_.FullName.Substring($out.Length + 1) }
    return $got
}
function PutFiles([string]$fs) {
@"
select vdisk file="$vhd"
select partition 1
format fs=$fs quick label=RECUP
"@ | Set-Content -Encoding ascii $dp
    diskpart /s $dp | Out-Null
    Start-Sleep -Seconds 2
    if ($fs -eq "fat32") { fsutil file createnew "V:\gros.bin" 150000000 | Out-Null }  # pousse les fichiers au-delà de la demi-adresse que Windows efface
    New-Item -ItemType Directory "V:\Vacances à Boké\Jour 1" -Force | Out-Null
    Copy-Item "$lib\*" "V:\Vacances à Boké\Jour 1"
    Set-Content "V:\garder.txt" "fichier toujours présent"
    Write-VolumeCache V
    Start-Sleep -Seconds 1
}
foreach ($fs in "ntfs", "exfat", "fat32") {
    PutFiles $fs
    Remove-Item "V:\Vacances à Boké" -Recurse -Force
    Write-VolumeCache V
    $got = Recover $fs @()
    foreach ($n in $wanted.Keys) { Check ($got.ContainsKey($wanted[$n])) "[$fs] $n récupéré à l'identique" }
    Check (@($got.Values | Where-Object { $_ -like "Vacances à Boké\Jour 1\*" }).Count -ge 5) "[$fs] dossiers d'origine retrouvés"
    Check (-not (@($got.Values) -like "*garder*")) "[$fs] les fichiers existants ne sont pas listés"
    # la clé du technicien : le logiciel se met à jour alors qu'il tourne depuis elle
    Copy-Item $Exe "V:\MareyaUSBFix.exe" -Force
    $p = Start-Process "V:\MareyaUSBFix.exe" -ArgumentList "/apply-update", "`"$([IO.Path]::GetFullPath($Exe))`"", (Get-FileHash $Exe).Hash -Wait -PassThru
    Check ($p.ExitCode -eq 0 -and (Get-FileHash "V:\MareyaUSBFix.exe").Hash -eq (Get-FileHash $Exe).Hash -and (Test-Path "V:\MareyaUSBFix.exe.ancien")) "[$fs] mise à jour depuis une clé (code $($p.ExitCode))"
}
PutFiles "ntfs"
Remove-Item "V:\Vacances à Boké" -Recurse -Force
Write-VolumeCache V
$ui = Join-Path $env:RUNNER_TEMP "reel"; $uiLog = [IO.Path]::GetFullPath((Join-Path $backing "..\ui.log"))
# un petit dossier personnel à sauvegarder, au cas où le compte de test serait vide
New-Item -ItemType Directory "$env:USERPROFILE\Music" -Force | Out-Null; Set-Content "$env:USERPROFILE\Music\mareya-test.txt" "chanson"
FakeCut @("0;99.5;24000;12600;.", "2;99.4;24000;10700;.") (Get-Date).AddDays(-3)
$p = Start-Process $Exe -ArgumentList "/ui-test", "V:\", "`"$ui`"", "/log", "`"$uiLog`"" -PassThru
if (-not $p.WaitForExit(240000)) { $p.Kill(); Check $false "[fenêtre] essai terminé à temps" }
Get-Content $uiLog -ErrorAction SilentlyContinue | ForEach-Object { Write-Host "    [fenêtre] $_" }
Check ($p.ExitCode -eq 0) "[fenêtre] récupération, sauvegarde et nettoyage depuis les vraies pages (problèmes : $($p.ExitCode))"
Check (Select-String -Path $uiLog -Pattern "bandeau batterie : L.ordinateur s.est éteint" -Quiet) "[fenêtre] coupure de batterie affichée à la réouverture"
Check (@(Get-ChildItem $ui -Recurse -Filter "photo1.jpg" -ErrorAction SilentlyContinue).Count -eq 1) "[fenêtre] photo récupérée dans le dossier choisi"
Remove-Item "$env:USERPROFILE\Music\mareya-test.txt" -Force
PutFiles "ntfs"
[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteFile("V:\Vacances à Boké\Jour 1\photo1.jpg", 'OnlyErrorDialogs', 'SendToRecycleBin')
[Microsoft.VisualBasic.FileIO.FileSystem]::DeleteDirectory("V:\Vacances à Boké", 'OnlyErrorDialogs', 'SendToRecycleBin')
Clear-RecycleBin -DriveLetter V -Force -ErrorAction SilentlyContinue
Write-VolumeCache V
$got = Recover "corbeille" @()
Check ($got[$wanted["photo1.jpg"]] -eq "Vacances à Boké\Jour 1\photo1.jpg") "[corbeille] fichier retrouvé avec son vrai nom ($($got[$wanted['photo1.jpg']]))"
Check ($got[$wanted["photo2.jpg"]] -eq "Vacances à Boké\Jour 1\photo2.jpg") "[corbeille] contenu d'un dossier jeté retrouvé à sa place ($($got[$wanted['photo2.jpg']]))"
PutFiles "ntfs"
@"
select vdisk file="$vhd"
select partition 1
format fs=ntfs quick label=FORMATE
"@ | Set-Content -Encoding ascii $dp
diskpart /s $dp | Out-Null
Start-Sleep -Seconds 2
$got = Recover "formate" @("/deep")
foreach ($n in "photo1.jpg", "photo2.jpg", "photo3.jpg", "dossier.zip") { Check ($got.ContainsKey($wanted[$n])) "[disque formaté] $n récupéré à l'identique" }
$p = Start-Process $Exe -ArgumentList "/recover", "V:\", "V:\ici" -Wait -PassThru
Check ($p.ExitCode -eq -1 -and -not (Test-Path "V:\ici")) "récupération vers le même disque refusée"

Write-Host "== Sauvegarde vérifiée"
$bs = [IO.Path]::GetFullPath((Join-Path $backing "..\client\Documents"))
$deep = "$bs\" + (("dossier au nom assez long pour dépasser la limite " * 1).Trim() + "\") * 6
[IO.Directory]::CreateDirectory("\\?\$deep") | Out-Null
[IO.File]::WriteAllText("\\?\${deep}chemin long.txt", "au bout du chemin")
Copy-Item "$lib\*" $bs
(Get-Item "$bs\photo1.jpg").LastWriteTime = [datetime]"2020-05-06 07:08:09"
New-Item -ItemType Junction "$bs\lien" -Target $lib | Out-Null
Set-Content "$bs\ouvert.txt" "verrouillé"
$lock = [IO.File]::Open("$bs\ouvert.txt", 'Open', 'ReadWrite', 'None')
$bl = Join-Path $backing "..\backup.log"
$p = Start-Process $Exe -ArgumentList "/backup", "`"$bs`"", "V:\", "/log", "`"$bl`"" -Wait -PassThru
$lock.Close()
Get-Content $bl | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 1) "le seul fichier verrouillé est signalé (code $($p.ExitCode))"
$dst = @(Get-ChildItem "V:\Sauvegarde Mareya" -Directory)
Check ($dst.Count -eq 1 -and $dst[0].Name -notlike "*en cours*") "sauvegarde terminée, au nom définitif"
$copy = (Get-ChildItem $dst[0].FullName -Directory | Select-Object -First 1).FullName + "\Documents"
foreach ($n in $wanted.Keys) { Check ((Get-FileHash -LiteralPath "$copy\$n").Hash -eq $wanted[$n]) "sauvegarde : $n identique" }
Check ([IO.File]::Exists("\\?\" + $copy + $deep.Substring($bs.Length) + "chemin long.txt")) "sauvegarde : chemins très longs copiés"
Check ((Get-Item "$copy\photo1.jpg").LastWriteTime -eq [datetime]"2020-05-06 07:08:09") "sauvegarde : dates conservées"
Check (-not (Test-Path "$copy\lien")) "sauvegarde : les liens ne sont pas suivis"
Check (Select-String -Path "$($dst[0].FullName)\Rapport de sauvegarde.txt" -Pattern 'ouvert.txt' -Quiet) "sauvegarde : le rapport nomme le fichier non copié"

Write-Host "== Clé illisible (« Vous devez formater le disque »)"
Add-Type @"
using System; using System.ComponentModel; using System.Runtime.InteropServices; using Microsoft.Win32.SafeHandles;
public static class Damage {
  [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)] static extern SafeFileHandle CreateFile(string n, uint a, uint s, IntPtr p, uint c, uint f, IntPtr t);
  [DllImport("kernel32.dll", SetLastError=true)] static extern bool DeviceIoControl(SafeFileHandle h, uint code, IntPtr i, int il, IntPtr o, int ol, out int r, IntPtr ov);
  [DllImport("kernel32.dll", SetLastError=true)] static extern bool WriteFile(SafeFileHandle h, byte[] b, int n, out int w, IntPtr ov);
  [DllImport("kernel32.dll", SetLastError=true)] static extern bool SetFilePointerEx(SafeFileHandle h, long d, IntPtr p, uint m);
  public static void Start(string volume, int bytes, long last) {
    using (var h = CreateFile(volume, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
      if (h.IsInvalid) throw new Win32Exception(); int r;
      if (!DeviceIoControl(h, 0x90018, IntPtr.Zero, 0, IntPtr.Zero, 0, out r, IntPtr.Zero)) throw new Win32Exception();  // verrouiller
      if (!WriteFile(h, new byte[bytes], bytes, out r, IntPtr.Zero)) throw new Win32Exception();
      if (last > 0) {  // NTFS : Windows se répare seul avec la copie du dernier secteur, l'effacer aussi
        DeviceIoControl(h, 0x90083, IntPtr.Zero, 0, IntPtr.Zero, 0, out r, IntPtr.Zero);
        if (!SetFilePointerEx(h, last, IntPtr.Zero, 0) || !WriteFile(h, new byte[512], 512, out r, IntPtr.Zero)) throw new Win32Exception();
      }
      if (!DeviceIoControl(h, 0x90020, IntPtr.Zero, 0, IntPtr.Zero, 0, out r, IntPtr.Zero)) throw new Win32Exception();  // démonter
    }
  }
}
"@
foreach ($fs in "ntfs", "exfat", "fat32") {
    PutFiles $fs
    $bytes = if ($fs -eq "fat32") { 512 } elseif ($fs -eq "exfat") { 6144 } else { 8192 }
    try { [Damage]::Start("\\.\V:", $bytes, $(if ($fs -eq "ntfs") { (Get-Partition -DriveLetter V).Size - 512 } else { 0 })) } catch { Write-Host "    $_" }
    Check (-not (Test-Path "V:\garder.txt") -and -not ([IO.DriveInfo]"V").IsReady) "[illisible $fs] (préparation) Windows ne sait plus lire la clé"
    $dl = "$bl.drives"; $p = Start-Process $Exe -ArgumentList "/drives", "/log", "`"$dl`"" -Wait -PassThru
    Check (Select-String -Path $dl -Pattern '^V: .*ILLISIBLE' -Quiet) "[illisible $fs] la clé est quand même proposée"
    if ($fs -eq "ntfs") {
        $got = Recover "illisible-$fs" @("/deep")
        foreach ($n in "photo1.jpg", "photo2.jpg", "photo3.jpg", "dossier.zip") { Check ($got.ContainsKey($wanted[$n])) "[illisible ntfs] $n retrouvé par son contenu" }
        continue
    }
    $got = Recover "illisible-$fs" @()
    Check (@($wanted.Keys | Where-Object { $got[$wanted[$_]] -eq "Vacances à Boké\Jour 1\$_" }).Count -eq $wanted.Count) "[illisible $fs] tous les fichiers retrouvés, avec leur nom et leur dossier"
}

@"
select vdisk file="$vhd"
detach vdisk
"@ | Set-Content -Encoding ascii $dp
diskpart /s $dp | Out-Null

Write-Host "== Vérifications : ordinateur"
$run = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MareyaTestVirus" -ErrorAction SilentlyContinue
Check ($null -eq $run) "entrée de démarrage du registre supprimée"
Check (-not (Test-Path $evilRun)) "script lancé par le registre supprimé"
schtasks /Query /TN "MareyaTestVirusTask" 2>$null | Out-Null
Check ($LASTEXITCODE -ne 0) "tâche planifiée du virus supprimée"
Check (-not (Test-Path $evilTask)) "script de la tâche planifiée supprimé"
Check (-not (Test-Path $evilStartup)) "script du dossier Démarrage supprimé"
$tm = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Policies\System" -Name "DisableTaskMgr" -ErrorAction SilentlyContinue
Check ($null -eq $tm) "Gestionnaire des tâches débloqué"
Check ($proc.HasExited -or -not (Get-Process -Id $proc.Id -ErrorAction SilentlyContinue)) "processus wscript du virus arrêté"

Write-Host "== Ordinateur : rien n'est supprimé définitivement"
Check (Test-Path $legitBat) "script .bat de l'utilisateur dans Démarrage conservé"
schtasks /Query /TN "MareyaTestLegitime" 2>$null | Out-Null
Check ($LASTEXITCODE -eq 0) "tâche d'un logiciel installé conservée"
Check (Test-Path "$legitDir\maj.vbs") "script d'un logiciel installé conservé"
$pcQ = "C:\Quarantaine Mareya USB Fix"
Check (Test-Path $pcQ) "quarantaine de l'ordinateur créée"
$weak = (Get-Acl $pcQ).Access | Where-Object {
    $_.IdentityReference.Translate([Security.Principal.SecurityIdentifier]).Value -notin 'S-1-5-32-544', 'S-1-5-18' -and
    ($_.FileSystemRights -band [Security.AccessControl.FileSystemRights]::WriteData) }
Check (-not $weak) "quarantaine de l'ordinateur : seuls les administrateurs peuvent y écrire"
$pcLog = Join-Path $backing "..\restore-pc.log"
$p = Start-Process $Exe -ArgumentList "/restore", "C:\", "/log", "`"$pcLog`"" -Wait -PassThru
Get-Content $pcLog | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0) "restauration de l'ordinateur sans erreur (code $($p.ExitCode))"
$run = Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MareyaTestVirus" -ErrorAction SilentlyContinue
Check ($run.MareyaTestVirus -eq "wscript.exe //B `"$evilRun`"") "valeur du registre restaurée à l'identique"
schtasks /Query /TN "MareyaTestVirusTask" 2>$null | Out-Null
Check ($LASTEXITCODE -eq 0) "tâche planifiée restaurée"
Check ((Test-Path $evilRun) -and (Test-Path $evilTask) -and (Test-Path $evilStartup)) "scripts restaurés à leur place"
Remove-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run" -Name "MareyaTestVirus" -ErrorAction SilentlyContinue
schtasks /Delete /TN "MareyaTestVirusTask" /F 2>$null | Out-Null
schtasks /Delete /TN "MareyaTestLegitime" /F 2>$null | Out-Null
Remove-Item $evilRun, $evilTask, $evilSleep, $evilStartup, $legitBat, $legitDir -Recurse -Force -ErrorAction SilentlyContinue

Write-Host "== Protection automatique : la copie installée suit les nouvelles versions"
$newDir = Join-Path $backing "..\version-recente"
dotnet build "$PSScriptRoot\..\src\MareyaUSBFix\MareyaUSBFix.csproj" -c Release -o $newDir -p:Version=99.0.0 --nologo -v q | Out-Null
$newExe = [IO.Path]::GetFullPath("$newDir\MareyaUSBFix.exe")
$installed = Join-Path $env:ProgramFiles "Mareya USB Fix\MareyaUSBFix.exe"
New-Item -ItemType Directory (Split-Path $installed) -Force | Out-Null
Copy-Item $Exe $installed -Force
schtasks /Create /TN "Mareya USB Fix" /TR "`"$installed`" /tray" /SC ONLOGON /RL HIGHEST /F | Out-Null
$old = Start-Process $installed -ArgumentList "/tray" -PassThru
Start-Sleep -Seconds 4
Check (-not $old.HasExited) "(préparation) ancienne protection en marche"
$prLog = Join-Path $backing "..\protection.log"
# (sans -Wait : PowerShell attendrait aussi la protection relancée, qui reste ouverte)
$p = Start-Process $newExe -ArgumentList "/protection-refresh", "/log", "`"$prLog`"" -PassThru
Check ($p.WaitForExit(60000)) "mise à jour de la protection terminée"
Get-Content $prLog | ForEach-Object { Write-Host "    $_" }
Start-Sleep -Seconds 3
Check ((Get-Item $installed).VersionInfo.FileVersion -like "99.0.0*") "copie installée remplacée par la version récente"
Check ($old.HasExited) "ancienne protection arrêtée"
$tray = @(Get-Process MareyaUSBFix -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $installed })
Check ($tray.Count -eq 1) "nouvelle protection en marche, une seule fois ($($tray.Count))"
$p = Start-Process $Exe -ArgumentList "/protection-refresh", "/log", "`"$prLog`"" -PassThru
Check ($p.WaitForExit(60000)) "mise à jour de la protection terminée"
Check ((Get-Item $installed).VersionInfo.FileVersion -like "99.0.0*") "une version plus ancienne ne remplace pas la récente"

Write-Host "== Mise à jour en un clic"
$upDir = Join-Path $backing "..\maj"; New-Item -ItemType Directory $upDir -Force | Out-Null
$mine = [IO.Path]::GetFullPath("$upDir\Outil client (1).exe"); Copy-Item $Exe $mine -Force
$before = (Get-Item $mine).VersionInfo.FileVersion; $sha = (Get-FileHash $newExe).Hash
$p = Start-Process $mine -ArgumentList "/apply-update", "`"$newExe`"", ("0" * 64) -Wait -PassThru
Check ($p.ExitCode -eq -1 -and (Get-Item $mine).VersionInfo.FileVersion -eq $before) "fichier modifié : mise à jour refusée, version actuelle intacte"
$p = Start-Process $mine -ArgumentList "/apply-update", "`"$newExe`"", $sha -Wait -PassThru
Check ($p.ExitCode -eq 0 -and (Get-Item $mine).VersionInfo.FileVersion -like "99.0.0*") "bonne empreinte : programme remplacé, même nom et même dossier"
Check (-not (Test-Path "$mine.nouveau")) "aucun fichier provisoire laissé"
Copy-Item $Exe $mine -Force; $ul = [IO.Path]::GetFullPath("$upDir\now.log")
$p = Start-Process $mine -ArgumentList "/update-now", "/log", "`"$ul`"" -Wait -PassThru
Get-Content $ul | ForEach-Object { Write-Host "    $_" }
if ($p.ExitCode -eq 2) { Write-Host "  (GitHub n'a pas répondu : vraie mise à jour non testée)" }
else { Check ($p.ExitCode -eq 0 -and (Get-Item $mine).VersionInfo.FileVersion -notlike "0.0.0*") "vraie mise à jour depuis GitHub (version $((Get-Item $mine).VersionInfo.FileVersion))" }
$json = '{"tag_name":"v9.8.7","assets":[{"name":"MareyaUSBFix.exe","digest":"sha256:' + ("ab" * 32) + '","browser_download_url":"https://github.com/mareya-group/mareya-usb-fix/releases/download/v9.8.7/MareyaUSBFix.exe"}]}'
$jf = [IO.Path]::GetFullPath("$upDir\r.json"); Set-Content $jf $json
$p = Start-Process $Exe -ArgumentList "/parse-release", "`"$jf`"" -Wait -PassThru
Check ($p.ExitCode -eq 0) "réponse de GitHub comprise"
Set-Content $jf $json.Replace("mareya-group/mareya-usb-fix/releases", "quelqu-un/autre/releases")
$p = Start-Process $Exe -ArgumentList "/parse-release", "`"$jf`"" -Wait -PassThru
Check ($p.ExitCode -eq 1) "téléchargement depuis une autre adresse refusé"

Write-Host "== Nettoyage"
$cl = Join-Path $backing "..\cleanup.log"
$p = Start-Process $Exe -ArgumentList "/cleanup", "/log", "`"$cl`"" -Wait -PassThru
Get-Content $cl | ForEach-Object { Write-Host "    $_" }
$tmp = Join-Path $env:LOCALAPPDATA "Temp"; $docs = [IO.Path]::GetFullPath((Join-Path $backing "..\docs-client"))
New-Item -ItemType Directory $docs, "$tmp\mareya-vieux" -Force | Out-Null
foreach ($f in "$tmp\mareya-vieux\a.tmp", "$tmp\mareya-neuf.tmp", "$docs\contrat.txt") { Set-Content $f "x" }
foreach ($f in "$tmp\mareya-vieux\a.tmp", "$docs\contrat.txt") { $i = Get-Item $f; $i.CreationTime = $i.LastWriteTime = (Get-Date).AddDays(-5) }
New-Item -ItemType Junction "$tmp\mareya-lien" -Target $docs | Out-Null
$p = Start-Process $Exe -ArgumentList "/cleanup-run", "temp", "/log", "`"$cl`"" -Wait -PassThru
Get-Content $cl | ForEach-Object { Write-Host "    $_" }
Check ($p.ExitCode -eq 0 -and -not (Test-Path "$tmp\mareya-vieux\a.tmp")) "vieux fichier temporaire supprimé"
Check (Test-Path "$tmp\mareya-neuf.tmp") "fichier temporaire récent conservé"
Check (Test-Path "$docs\contrat.txt") "document visé par un lien jamais supprimé"
$rk = "HKCU:\Software\Microsoft\Windows\CurrentVersion"
New-ItemProperty "$rk\Run" -Name "MareyaTestDemarrage" -Value "notepad.exe" -Force | Out-Null
$p = Start-Process $Exe -ArgumentList "/startup-off", "MareyaTestDemarrage" -Wait -PassThru
$flag = (Get-ItemProperty "$rk\Explorer\StartupApproved\Run" -Name "MareyaTestDemarrage" -ErrorAction SilentlyContinue).MareyaTestDemarrage
Check ($p.ExitCode -eq 0 -and $flag.Length -eq 12 -and $flag[0] -eq 3) "programme désactivé au démarrage, comme le Gestionnaire des tâches"
Check ((Get-ItemProperty "$rk\Run").MareyaTestDemarrage -eq "notepad.exe") "désactiver ne supprime rien"
$p = Start-Process $Exe -ArgumentList "/startup-on", "MareyaTestDemarrage" -Wait -PassThru
Check ((Get-ItemProperty "$rk\Explorer\StartupApproved\Run").MareyaTestDemarrage[0] -eq 2) "programme réactivé"
Remove-ItemProperty "$rk\Run", "$rk\Explorer\StartupApproved\Run" -Name "MareyaTestDemarrage" -ErrorAction SilentlyContinue

schtasks /Delete /TN "Mareya USB Fix" /F | Out-Null
$tray | Stop-Process -Force -ErrorAction SilentlyContinue

# Nettoyage
Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
subst "$($Letter):" /D | Out-Null

Write-Host ""
if ($failures.Count -gt 0) {
    Write-Host "$($failures.Count) vérification(s) en échec." -ForegroundColor Red
    exit 1
}
Write-Host "Toutes les vérifications sont passées." -ForegroundColor Green
