# ==============================================================================
# RetroBatGameModeWidget -- Package Installer (PowerShell, EN/FR bilingual)
# EN: Same logic as VS-generated Add-AppDevPackage.ps1:
#     1. Find signed MSIX in the script's own folder (no recursion).
#        Prefer WAP-built (.Package_ in name = signed by VS).
#     2. If cert not yet trusted: install to CurrentUser\TrustedPeople (no Admin)
#     3. Add-AppxPackage -ForceApplicationShutdown
# FR: Meme logique que le Add-AppDevPackage.ps1 genere par VS:
#     1. Trouver le MSIX signe dans le dossier du script (pas de recursion).
#        Preferer le WAP (.Package_ dans le nom = signe par VS).
#     2. Si cert pas encore approuve : installer dans CurrentUser\TrustedPeople (sans Admin)
#     3. Add-AppxPackage -ForceApplicationShutdown
# ==============================================================================

param(
    [string]$SearchPath = $PSScriptRoot
)

# Setup logging
$logFile = Join-Path $PSScriptRoot "widget_installation_log.txt"
function Write-Log {
    param([string]$message)
    $timestamp = Get-Date -Format "yyyy-MM-dd HH:mm:ss"
    $logMessage = "[$timestamp] $message"
    Write-Host $logMessage
    Add-Content -Path $logFile -Value $logMessage -ErrorAction SilentlyContinue
}

Write-Log "=== Widget Installation Started ==="
Write-Log "SearchPath: $SearchPath"
Write-Log "PowerShell Version: $($PSVersionTable.PSVersion)"
Write-Log "Current User: $([System.Environment]::UserName)"
Write-Log "OS Version: $([System.Environment]::OSVersion.VersionString)"

# ------------------------------------------------------------------
# Detect UI language.
# ------------------------------------------------------------------
$uiCulture = [System.Globalization.CultureInfo]::CurrentUICulture.Name
$isFrench = $uiCulture -like 'fr*'

Write-Log "UI Culture: $uiCulture"

function Loc($en, $fr) {
    if ($isFrench) { return $fr } else { return $en }
}

# ------------------------------------------------------------------
# EN/FR: Find the MSIX -- prefer WAP-built (.Package_ in name = signed by VS).
#        Search ONLY the script's own folder (no recursion).
# ------------------------------------------------------------------
Write-Log "Searching for MSIX package in: $SearchPath"

$msix = Get-ChildItem -Path $SearchPath -Filter "*.Package_*.msix" -ErrorAction SilentlyContinue |
        Where-Object { $_.FullName -notlike "*Debug*" } |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1

if (-not $msix) {
    Write-Log "No .Package_*.msix found, trying regular .msix search"
    $msix = Get-ChildItem -Path $SearchPath -Filter "*.msix" -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notlike "*Debug*" } |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
}

if (-not $msix) {
    Write-Log "No .msix found in main folder, searching subfolders"
    # Last chance: subfolders (developer convenience, not for production).
    $msix = Get-ChildItem -Path $SearchPath -Filter "*.Package_*.msix" -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -notlike "*Debug*" } |
            Sort-Object LastWriteTime -Descending |
            Select-Object -First 1
}

if (-not $msix) {
    Write-Log "ERROR: No .msix file found in: $SearchPath"
    Write-Host (Loc "[ERROR] No .msix file found in: $SearchPath" `
                     "[ERROR] Aucun fichier .msix trouve dans : $SearchPath") -ForegroundColor Red
    Write-Host (Loc "        The .msix must sit next to Install_Widget_Package.bat." `
                     "        Le .msix doit etre a cote de Install_Widget_Package.bat.") -ForegroundColor Yellow
    Write-Host (Loc "        Compile via the RetroBatGameModeWidget.Package wapproj in VS" `
                     "        Compilez via le projet WAP RetroBatGameModeWidget.Package dans VS") -ForegroundColor Yellow
    Write-Host (Loc "        (right-click -> Publish -> Create App Packages)." `
                     "        (clic droit -> Publier -> Creer des packages).") -ForegroundColor Yellow
    Write-Log "Installation failed: No MSIX file found"
    exit 1
}

Write-Log "Package found: $($msix.FullName)"
Write-Log "Package size: $($msix.Length) bytes"
Write-Log "Package last modified: $($msix.LastWriteTime)"

Write-Host (Loc "[INFO] Package found: $($msix.FullName)" `
                 "[INFO] Package trouve : $($msix.FullName)") -ForegroundColor Cyan

# ------------------------------------------------------------------
# EN/FR: Check if the MSIX signature is already trusted.
# ------------------------------------------------------------------
Write-Log "Checking MSIX signature..."
try {
    $signature = Get-AuthenticodeSignature $msix.FullName
    $signerCert = $signature.SignerCertificate

    Write-Log "Signature status: $($signature.Status)"
    Write-Host (Loc "[INFO] Signature status: $($signature.Status)" `
                     "[INFO] Statut de la signature : $($signature.Status)") -ForegroundColor Cyan

    if (-not $signerCert) {
        Write-Log "ERROR: MSIX is not digitally signed"
        Write-Host (Loc "[ERROR] The MSIX is not digitally signed." `
                         "[ERROR] Le MSIX n'est pas signe numeriquement.") -ForegroundColor Red
        Write-Host (Loc "        Compile via the RetroBatGameModeWidget.Package wapproj in VS." `
                         "        Compilez via le projet WAP RetroBatGameModeWidget.Package dans VS.") -ForegroundColor Yellow
        Write-Log "Installation failed: MSIX not signed"
        exit 1
    }

    Write-Log "Certificate subject: $($signerCert.Subject)"
    Write-Log "Certificate issuer: $($signerCert.Issuer)"
    Write-Log "Certificate valid from: $($signerCert.NotBefore) to: $($signerCert.NotAfter)"

    Write-Host (Loc "[INFO] Certificate subject: $($signerCert.Subject)" `
                     "[INFO] Sujet du certificat : $($signerCert.Subject)") -ForegroundColor Cyan
    Write-Host (Loc "[INFO] Certificate issuer: $($signerCert.Issuer)" `
                     "[INFO] Emetteur du certificat : $($signerCert.Issuer)") -ForegroundColor Cyan
    Write-Host (Loc "[INFO] Certificate valid from: $($signerCert.NotBefore) to: $($signerCert.NotAfter)" `
                     "[INFO] Certificat valide du : $($signerCert.NotBefore) au : $($signerCert.NotAfter)") -ForegroundColor Cyan

    $needInstallCert = ($signature.Status -ne "Valid")
    Write-Log "Certificate installation needed: $needInstallCert"

    if ($needInstallCert) {
        Write-Log "Installing certificate to CurrentUser\TrustedPeople..."
        Write-Host (Loc "[INFO] Certificate not yet trusted. Installing to CurrentUser\TrustedPeople..." `
                         "[INFO] Certificat non encore approuve. Installation dans CurrentUser\TrustedPeople...") -ForegroundColor Cyan

        $cerPath = Join-Path $PSScriptRoot "RetroBatGameModeWidget_Signing.cer"
        try {
            [IO.File]::WriteAllBytes($cerPath, $signerCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

            Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\CurrentUser\TrustedPeople" | Out-Null
            Write-Log "Certificate installed successfully"
            Write-Host (Loc "[SUCCESS] Certificate installed to CurrentUser\TrustedPeople (no Admin)." `
                             "[SUCCESS] Certificat installe dans CurrentUser\TrustedPeople (sans Admin).") -ForegroundColor Green

            Remove-Item $cerPath -ErrorAction SilentlyContinue
        } catch {
            Write-Log "ERROR installing certificate: $($_.Exception.Message)"
            Write-Host (Loc "[WARNING] Could not install certificate: $($_.Exception.Message)" `
                             "[WARNING] Impossible d'installer le certificat : $($_.Exception.Message)") -ForegroundColor Yellow
            Write-Host (Loc "[INFO] Attempting installation anyway..." `
                             "[INFO] Tentative d'installation quand meme...") -ForegroundColor Yellow
        }
    } else {
        Write-Log "Certificate already trusted"
        Write-Host (Loc "[INFO] Certificate already trusted. No installation needed." `
                         "[INFO] Certificat deja approuve. Aucune installation necessaire.") -ForegroundColor Green
    }
} catch {
    Write-Log "ERROR checking signature: $($_.Exception.Message)"
    Write-Log "Full error: $($_.Exception.ToString())"
    Write-Host (Loc "[ERROR] Error checking signature: $($_.Exception.Message)" `
                     "[ERROR] Erreur lors de la verification de la signature : $($_.Exception.Message)") -ForegroundColor Red
    Write-Log "Installation failed: Signature check error"
    exit 1
}

# ------------------------------------------------------------------
# EN/FR: Install the MSIX package for the current user (no Admin required).
# ------------------------------------------------------------------
Write-Host ""
Write-Log "Attempting standard MSIX installation..."
Write-Host (Loc "[EXEC] Installing the MSIX package..." `
                 "[EXEC] Installation du package MSIX...") -ForegroundColor Cyan
try {
    Add-AppxPackage -Path $msix.FullName -ForceApplicationShutdown -ErrorAction Stop
    Write-Log "Standard installation succeeded"
    Write-Host ""
    Write-Host (Loc "[SUCCESS] RetroBat Game Mode widget installed successfully!" `
                     "[SUCCESS] Widget RetroBat Game Mode installe avec succes !") -ForegroundColor Green
    Write-Host (Loc "         Open Win+G and add the widget from the gallery." `
                     "          Ouvrez Win+G et ajoutez le widget depuis la galerie.") -ForegroundColor Green
    Write-Log "=== Widget Installation Completed Successfully ==="
} catch {
    Write-Log "ERROR: Standard installation failed: $($_.Exception.Message)"
    Write-Log "Full error: $($_.Exception.ToString())"
    Write-Host ""
    Write-Host (Loc "[ERROR] Installation failed:" `
                     "[ERROR] L'installation a echoue :") -ForegroundColor Red
    Write-Host "        $($_.Exception.Message)" -ForegroundColor Red

    # Additional diagnostic information
    Write-Host ""
    Write-Log "Attempting installation with AllowUnsigned flag..."
    Write-Host (Loc "[INFO] Attempting installation with more permissive options..." `
                     "[INFO] Tentative d'installation avec des options plus permissives...") -ForegroundColor Yellow

    try {
        # Try with AllowUnsigned flag (may work on some systems)
        Add-AppxPackage -Path $msix.FullName -ForceApplicationShutdown -AllowUnsigned -ErrorAction Stop
        Write-Log "AllowUnsigned installation succeeded"
        Write-Host ""
        Write-Host (Loc "[SUCCESS] RetroBat Game Mode widget installed successfully with AllowUnsigned!" `
                         "[SUCCESS] Widget RetroBat Game Mode installe avec succes avec AllowUnsigned !") -ForegroundColor Green
        Write-Log "=== Widget Installation Completed Successfully (AllowUnsigned) ==="
    } catch {
        Write-Log "ERROR: AllowUnsigned installation failed: $($_.Exception.Message)"
        Write-Log "Full error: $($_.Exception.ToString())"
        Write-Host ""
        Write-Host (Loc "[ERROR] Installation with AllowUnsigned also failed:" `
                     "[ERROR] L'installation avec AllowUnsigned a aussi echoue :") -ForegroundColor Red
        Write-Host "        $($_.Exception.Message)" -ForegroundColor Red

        # Check if sideloading is enabled
        Write-Host ""
        Write-Log "Checking sideloading status..."
        Write-Host (Loc "[INFO] Checking if sideloading is enabled..." `
                     "[INFO] Verification si le sideloading est active...") -ForegroundColor Yellow
        try {
            $sideload = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -Name "AllowAllTrustedApps" -ErrorAction SilentlyContinue
            Write-Log "AllowAllTrustedApps value: $($sideload.AllowAllTrustedApps)"
            if ($sideload.AllowAllTrustedApps -eq 1) {
                Write-Host (Loc "[INFO] Sideloading is enabled." `
                                 "[INFO] Le sideloading est active.") -ForegroundColor Green
            } else {
                Write-Host (Loc "[WARNING] Sideloading may not be enabled." `
                                 "[WARNING] Le sideloading n'est peut-etre pas active.") -ForegroundColor Yellow
            }
        } catch {
            Write-Log "ERROR checking sideloading: $($_.Exception.Message)"
            Write-Host (Loc "[WARNING] Could not check sideloading status." `
                             "[WARNING] Impossible de verifier le statut du sideloading.") -ForegroundColor Yellow
        }

        Write-Log "=== Widget Installation Failed ==="
        exit 1
    }
}
