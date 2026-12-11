Write-Host "========================================================" -ForegroundColor Cyan
Write-Host "  2-Controller-in-1 Driver Installer (ViGEmBus + HidHide)" -ForegroundColor Cyan
Write-Host "========================================================" -ForegroundColor Cyan
Write-Host ""
Write-Host "[1/2] Installing ViGEmBus..." -ForegroundColor Yellow
winget install -e --id ViGEm.ViGEmBus --accept-package-agreements --accept-source-agreements
Write-Host ""
Write-Host "[2/2] Installing HidHide..." -ForegroundColor Yellow
winget install -e --id Nefarius.HidHide --accept-package-agreements --accept-source-agreements
Write-Host ""
Write-Host "========================================================" -ForegroundColor Green
Write-Host "Done! Reboot Windows if prompted by HidHide, then add" -ForegroundColor Green
Write-Host "TwdHotseat.exe to HidHide Applications whitelist and" -ForegroundColor Green
Write-Host "hide your two physical controllers in the Devices tab." -ForegroundColor Green
Write-Host "========================================================" -ForegroundColor Green
