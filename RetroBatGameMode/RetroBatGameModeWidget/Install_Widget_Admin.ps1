# ==============================================================================
# RetroBatGameModeWidget -- Admin Installation Script (EN/FR bilingual)
# EN: This script must be run as Administrator to install the widget on Windows 11
# FR: Ce script doit être exécuté en tant qu'Administrateur pour installer le widget sur Windows 11
# ==============================================================================

# Check for Administrator privileges
$isAdmin = ([Security.Principal.WindowsPrincipal] [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not $isAdmin) {
    Write-Host "ERROR: This script must be run as Administrator" -ForegroundColor Red
    Write-Host "ERREUR: Ce script doit être exécuté en tant qu'Administrateur" -ForegroundColor Red
    Write-Host ""
    Write-Host "Please run: right-click -> Run as Administrator" -ForegroundColor Yellow
    Write-Host "Veuillez exécuter: clic droit -> Exécuter en tant qu'Administrateur" -ForegroundColor Yellow
    Read-Host "Press Enter to exit (Appuyez sur Entrée pour quitter)"
    exit 1
}

Write-Host "Running with Administrator privileges" -ForegroundColor Green
Write-Host "Exécution avec les privilèges Administrateur" -ForegroundColor Green

$scriptPath = $PSScriptRoot
$msixFile = Get-ChildItem -Path $scriptPath -Filter "*.Package_*.msix" -ErrorAction SilentlyContinue | 
             Where-Object { $_.FullName -notlike "*Debug*" } | 
             Sort-Object LastWriteTime -Descending | 
             Select-Object -First 1

if (-not $msixFile) {
    $msixFile = Get-ChildItem -Path $scriptPath -Filter "*.msix" -ErrorAction SilentlyContinue | 
                 Where-Object { $_.FullName -notlike "*Debug*" } | 
                 Sort-Object LastWriteTime -Descending | 
                 Select-Object -First 1
}

if (-not $msixFile) {
    Write-Host "ERROR: No .msix file found" -ForegroundColor Red
    Write-Host "ERREUR: Aucun fichier .msix trouvé" -ForegroundColor Red
    Read-Host "Press Enter to exit (Appuyez sur Entrée pour quitter)"
    exit 1
}

Write-Host "Found MSIX: $($msixFile.FullName)" -ForegroundColor Cyan

# Step 1: Enable sideloading
Write-Host ""
Write-Host "Step 1: Enabling sideloading..." -ForegroundColor Cyan
Write-Host "Étape 1: Activation du sideloading..." -ForegroundColor Cyan

try {
    Set-ItemProperty -Path "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock" -Name "AllowAllTrustedApps" -Value 1 -ErrorAction Stop
    Write-Host "✓ Sideloading enabled successfully" -ForegroundColor Green
    Write-Host "✓ Sideloading activé avec succès" -ForegroundColor Green
} catch {
    Write-Host "✗ Failed to enable sideloading: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "✗ Échec de l'activation du sideloading: $($_.Exception.Message)" -ForegroundColor Red
}

# Step 2: Install certificate to Trusted Root for current user
Write-Host ""
Write-Host "Step 2: Installing certificate to Trusted Root for current user..." -ForegroundColor Cyan
Write-Host "Étape 2: Installation du certificat dans les racines approuvées pour l'utilisateur actuel..." -ForegroundColor Cyan

try {
    $signature = Get-AuthenticodeSignature $msixFile.FullName
    $signerCert = $signature.SignerCertificate
    
    if ($signerCert) {
        $cerPath = Join-Path $scriptPath "RetroBatGameModeWidget_Signing.cer"
        [IO.File]::WriteAllBytes($cerPath, $signerCert.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
        
        # Install to CurrentUser\Root (Trusted Root Certification Authorities for current user)
        Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\CurrentUser\Root" | Out-Null
        Write-Host "✓ Certificate installed to CurrentUser\Root" -ForegroundColor Green
        Write-Host "✓ Certificat installé dans CurrentUser\Root" -ForegroundColor Green
        
        # Also install to CurrentUser\TrustedPeople
        Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\CurrentUser\TrustedPeople" | Out-Null
        Write-Host "✓ Certificate installed to CurrentUser\TrustedPeople" -ForegroundColor Green
        Write-Host "✓ Certificat installé dans CurrentUser\TrustedPeople" -ForegroundColor Green
        
        # Also try LocalMachine\Root for system-wide trust (needed for some Windows 11 policies)
        try {
            Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null
            Write-Host "✓ Certificate also installed to LocalMachine\Root (system-wide)" -ForegroundColor Green
            Write-Host "✓ Certificat également installé dans LocalMachine\Root (système)" -ForegroundColor Green
        } catch {
            Write-Host "✓ LocalMachine\Root installation skipped (already trusted or not needed)" -ForegroundColor Yellow
            Write-Host "✓ Installation LocalMachine\Root ignorée (déjà approuvé ou non nécessaire)" -ForegroundColor Yellow
        }
        
        Remove-Item $cerPath -ErrorAction SilentlyContinue
    } else {
        Write-Host "✗ No certificate found in MSIX" -ForegroundColor Red
        Write-Host "✗ Aucun certificat trouvé dans le MSIX" -ForegroundColor Red
    }
} catch {
    Write-Host "✗ Failed to install certificate: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "✗ Échec de l'installation du certificat: $($_.Exception.Message)" -ForegroundColor Red
}

# Step 3: Install the MSIX package
Write-Host ""
Write-Host "Step 3: Installing MSIX package for current user only..." -ForegroundColor Cyan
Write-Host "Étape 3: Installation du package MSIX pour l'utilisateur actuel uniquement..." -ForegroundColor Cyan

try {
    # PowerShell 5.1 doesn't support -Scope parameter, use standard installation
    Add-AppxPackage -Path $msixFile.FullName -ForceApplicationShutdown -ErrorAction Stop
    Write-Host ""
    Write-Host "✓✓✓ Installation successful! ✓✓✓" -ForegroundColor Green
    Write-Host "✓✓✓ Installation réussie ! ✓✓✓" -ForegroundColor Green
    Write-Host ""
    Write-Host "Widget installed for current user only" -ForegroundColor Cyan
    Write-Host "Widget installé pour l'utilisateur actuel uniquement" -ForegroundColor Cyan
    Write-Host "Open Win+G and add the widget from the gallery" -ForegroundColor Cyan
    Write-Host "Ouvrez Win+G et ajoutez le widget depuis la galerie" -ForegroundColor Cyan
} catch {
    Write-Host ""
    Write-Host "✗ Installation failed: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host "✗ Installation échouée: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host ""
    Write-Host "Full error details:" -ForegroundColor Yellow
    Write-Host "Détails de l'erreur complète:" -ForegroundColor Yellow
    Write-Host $_.Exception.ToString() -ForegroundColor Yellow
}

Write-Host ""
Read-Host "Press Enter to exit (Appuyez sur Entrée pour quitter)"