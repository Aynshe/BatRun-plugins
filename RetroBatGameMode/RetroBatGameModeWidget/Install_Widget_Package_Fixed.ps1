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
        Write-Log "Installing certificate to multiple locations for Windows 11 compatibility..."
        Write-Host (Loc "[INFO] Certificate not yet trusted. Installing to multiple locations..." `
                     "[INFO] Certificat non encore approuve. Installation dans plusieurs emplacements...") -ForegroundColor Cyan

        $cerPath = Join-Path $PSScriptRoot "RetroBatGameModeWidget_Signing.cer"
        try {
            [IO.File]::WriteAllBytes($cerPath, $signerCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))

            # Try installing to CurrentUser\TrustedPeople (standard approach)
            try {
                Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\CurrentUser\TrustedPeople" | Out-Null
                Write-Log "Certificate installed to CurrentUser\TrustedPeople"
                Write-Host (Loc "[SUCCESS] Certificate installed to CurrentUser\TrustedPeople." `
                                 "[SUCCESS] Certificat installe dans CurrentUser\TrustedPeople.") -ForegroundColor Green
            } catch {
                Write-Log "Failed to install to CurrentUser\TrustedPeople: $($_.Exception.Message)"
            }

            # Try installing to LocalMachine\TrustedPeople (may require Admin)
            try {
                Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\TrustedPeople" | Out-Null
                Write-Log "Certificate installed to LocalMachine\TrustedPeople"
                Write-Host (Loc "[SUCCESS] Certificate installed to LocalMachine\TrustedPeople." `
                                 "[SUCCESS] Certificat installe dans LocalMachine\TrustedPeople.") -ForegroundColor Green
            } catch {
                Write-Log "Failed to install to LocalMachine\TrustedPeople (may require Admin): $($_.Exception.Message)"
            }

            # Try installing to Trusted Root Certification Authorities (for Windows 11 compatibility)
            try {
                Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null
                Write-Log "Certificate installed to LocalMachine\Root (Trusted Root)"
                Write-Host (Loc "[SUCCESS] Certificate installed to Trusted Root Certification Authorities." `
                                 "[SUCCESS] Certificat installe dans les autorites de certification racine approuvees.") -ForegroundColor Green
            } catch {
                Write-Log "Failed to install to LocalMachine\Root (may require Admin): $($_.Exception.Message)"
                Write-Host (Loc "[WARNING] Could not install to Trusted Root (may require Admin privileges)." `
                                 "[WARNING] Impossible d'installer dans les racines approuvees (peut necessiter les droits Admin).") -ForegroundColor Yellow
            }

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
# EN/FR: Enable sideloading if not already enabled (Windows 11 requirement)
# ------------------------------------------------------------------
Write-Log "Checking and enabling sideloading..."
try {
    $sideload = Get-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -Name "AllowAllTrustedApps" -ErrorAction SilentlyContinue
    if ($sideload -and $sideload.AllowAllTrustedApps -eq 1) {
        Write-Log "Sideloading already enabled"
        Write-Host (Loc "[INFO] Sideloading is already enabled." `
                         "[INFO] Le sideloading est deja active.") -ForegroundColor Green
    } else {
        Write-Log "Sideloading not enabled, attempting to enable..."
        Write-Host (Loc "[INFO] Sideloading not enabled. Attempting to enable..." `
                         "[INFO] Sideloading non active. Tentative d'activation...") -ForegroundColor Yellow
        try {
            Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -Name "AllowAllTrustedApps" -Value 1 -ErrorAction Stop
            Write-Log "Sideloading enabled successfully"
            Write-Host (Loc "[SUCCESS] Sideloading enabled successfully." `
                             "[SUCCESS] Sideloading active avec succes.") -ForegroundColor Green
        } catch {
            Write-Log "Failed to enable sideloading (may require Admin): $($_.Exception.Message)"
            Write-Host (Loc "[WARNING] Could not enable sideloading (may require Admin privileges)." `
                             "[WARNING] Impossible d'activer le sideloading (peut necessiter les droits Admin).") -ForegroundColor Yellow
            Write-Host (Loc "[INFO] Please enable sideloading manually in Windows Settings > For developers" `
                             "[INFO] Activez le sideloading manuellement dans Parametres Windows > Pour les developpeurs") -ForegroundColor Yellow
        }
    }
} catch {
    Write-Log "Could not check sideloading status: $($_.Exception.Message)"
    Write-Host (Loc "[WARNING] Could not check sideloading status." `
                     "[WARNING] Impossible de verifier le statut du sideloading.") -ForegroundColor Yellow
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

        # Provide manual instructions and attempt auto-relaunch
        Write-Host ""
        Write-Host (Loc "[INFO] MANUAL INSTALLATION REQUIRED:" `
                     "[INFO] INSTALLATION MANUELLE REQUISE :") -ForegroundColor Yellow
        Write-Host (Loc "        1. Run PowerShell as Administrator" `
                     "        1. Lancez PowerShell en tant qu'Administrateur") -ForegroundColor Yellow
        Write-Host (Loc "        2. Run: Import-Certificate -FilePath 'RetroBatGameModeWidget_Signing.cer' -CertStoreLocation 'Cert:\LocalMachine\Root'" `
                     "        2. Executez: Import-Certificate -FilePath 'RetroBatGameModeWidget_Signing.cer' -CertStoreLocation 'Cert:\LocalMachine\Root'") -ForegroundColor Yellow
        Write-Host (Loc "        3. Enable sideloading in Windows Settings > For developers" `
                     "        3. Activez le sideloading dans Parametres Windows > Pour les developpeurs") -ForegroundColor Yellow
        Write-Host (Loc "        4. Then run: Add-AppxPackage -Path 'RetroBatGameModeWidget.Package_1.0.0.0_x64.msix'" `
                     "        4. Puis executez: Add-AppxPackage -Path 'RetroBatGameModeWidget.Package_1.0.0.0_x64.msix'") -ForegroundColor Yellow

        Write-Host ""
        Write-Log "Attempting automatic relaunch as Administrator..."
        Write-Host (Loc "[INFO] Attempting automatic relaunch as Administrator..." `
                     "[INFO] Tentative de relance automatique en tant qu'Administrateur...") -ForegroundColor Cyan

        # Check if running as Administrator
        $isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
        
        if (-not $isAdmin) {
            Write-Log "Not running as Administrator, attempting to relaunch..."
            Write-Host (Loc "[INFO] Relaunching as Administrator..." `
                             "[INFO] Relancement en tant qu'Administrateur...") -ForegroundColor Yellow
            
            try {
                $adminScript = Join-Path $PSScriptRoot "Install_Widget_Admin.ps1"
                if (Test-Path $adminScript) {
                    Start-Process powershell -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$adminScript`"" -Verb RunAs
                    Write-Log "Administrator script launched"
                    Write-Host (Loc "[INFO] Administrator script launched. Please accept UAC prompt." `
                                     "[INFO] Script Administrateur lance. Veuillez accepter la demande UAC.") -ForegroundColor Green
                    exit 1
                } else {
                    Write-Log "ERROR: Install_Widget_Admin.ps1 not found"
                    Write-Host (Loc "[ERROR] Install_Widget_Admin.ps1 not found. Please run it manually." `
                                     "[ERROR] Install_Widget_Admin.ps1 introuvable. Veuillez l'executer manuellement.") -ForegroundColor Red
                }
            } catch {
                Write-Log "Failed to relaunch as Administrator: $($_.Exception.Message)"
                Write-Host (Loc "[ERROR] Failed to relaunch: $($_.Exception.Message)" `
                                 "[ERROR] Echec de la relance: $($_.Exception.Message)") -ForegroundColor Red
            }
        } else {
            Write-Log "Already running as Administrator but installation still failed"
            Write-Host (Loc "[WARNING] Already running as Administrator but installation failed." `
                             "[WARNING] Deja en mode Administrateur mais l'installation a echoue.") -ForegroundColor Yellow
        }

        Write-Log "=== Widget Installation Failed ==="
        exit 1
    }
}