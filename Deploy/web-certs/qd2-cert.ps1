<#
.SYNOPSIS
  Сертификаты для входа в веб qd2 (docs/tasks/web-internet-access.md). Запускается на машине того, кто выдаёт.

.DESCRIPTION
  init    — один раз: корневой сертификат (ключ остаётся в хранилище Windows текущего пользователя) и пустой список.
  backup  — резервная копия корневого ключа в .pfx под паролем. Без неё потеря машины = выпуск всего заново.
  issue   — сертификат на один компьютер: .pfx и пароль к нему; строка добавляется в список разрешённых.
  revoke  — убрать из списка (по отпечатку или части подписи).
  list    — кто в списке и когда кончается срок.

  На сервер копируются только qd2-root.cer (один раз) и allowed.txt (после каждого issue и revoke).

.EXAMPLE
  .\qd2-cert.ps1 init
  .\qd2-cert.ps1 issue -Owner "Иванова А." -Computer "ноутбук"
  .\qd2-cert.ps1 revoke -Match "Иванова"
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('init', 'backup', 'issue', 'revoke', 'list')][string]$Command,
    [string]$Owner,
    [string]$Computer,
    [string]$Match,
    [int]$Years = 2,
    [string]$Folder = (Join-Path $env:USERPROFILE 'qd2-certs'),
    [string]$RootName = 'qd2 web root'
)

$ErrorActionPreference = 'Stop'
$store = 'Cert:\CurrentUser\My'
$rootFile = Join-Path $Folder 'qd2-root.cer'
$listFile = Join-Path $Folder 'allowed.txt'

function Get-RootCertificate {
    if (-not (Test-Path $rootFile)) { throw "Нет $rootFile. Сначала: .\qd2-cert.ps1 init" }
    $public = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 $rootFile
    $root = Get-Item "$store\$($public.Thumbprint)" -ErrorAction SilentlyContinue
    if (-not $root -or -not $root.HasPrivateKey) {
        throw "Закрытого ключа корня нет в хранилище этого пользователя. Восстановите его из резервной копии (.pfx)."
    }
    $root
}

function Read-List { @(if (Test-Path $listFile) { Get-Content $listFile -Encoding UTF8 }) }

function Save-List([string[]]$lines) {
    # Прежняя версия остаётся рядом: случайный отзыв легко вернуть.
    if (Test-Path $listFile) { Copy-Item $listFile "$listFile.bak" -Force }
    Set-Content $listFile -Value $lines -Encoding UTF8
}

function New-Password {
    # Без похожих знаков (0 O, 1 l I): пароль вводят руками при установке.
    $alphabet = 'abcdefghijkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789'
    $bytes = New-Object byte[] 16
    $random = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    $random.GetBytes($bytes)
    -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })
}

switch ($Command) {
    'init' {
        if (Test-Path $rootFile) { throw "$rootFile уже есть. Новый корень отменил бы все выданные сертификаты." }
        New-Item -ItemType Directory -Force $Folder | Out-Null
        $root = New-SelfSignedCertificate -Type Custom -Subject "CN=$RootName" -CertStoreLocation $store `
            -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
            -KeyUsage CertSign, CRLSign -KeyUsageProperty Sign -NotAfter (Get-Date).AddYears(10) `
            -TextExtension @('2.5.29.19={critical}{text}CA=1&pathlength=0')
        Export-Certificate -Cert $root -FilePath $rootFile | Out-Null
        if (-not (Test-Path $listFile)) {
            Save-List '# Отпечаток; чей, какой компьютер; до какой даты. Строка убрана - вход закрыт.'
        }
        "Корень создан: $rootFile"
        "Список разрешённых: $listFile"
        "Теперь сделайте резервную копию: .\qd2-cert.ps1 backup"
    }
    'backup' {
        $root = Get-RootCertificate
        $password = Read-Host 'Пароль для резервной копии корня' -AsSecureString
        if ($password.Length -lt 12) { throw 'Пароль копии корня — не короче 12 знаков.' }
        $file = Join-Path $Folder 'qd2-root-backup.pfx'
        Export-PfxCertificate -Cert $root -FilePath $file -Password $password -ChainOption EndEntityCertOnly | Out-Null
        "Копия: $file. Перенесите её в надёжное место вне этой машины."
    }
    'issue' {
        if (-not $Owner -or -not $Computer) { throw 'Нужны -Owner (чей) и -Computer (какой компьютер).' }
        # Запятая и «;» ломают имя сертификата и строку списка.
        if ("$Owner$Computer" -match '[;,=+<>"#\\]') { throw 'В -Owner и -Computer не должно быть знаков ; , = + < > " # \' }
        $root = Get-RootCertificate
        $until = (Get-Date).AddYears($Years)
        if ($until -gt $root.NotAfter) { $until = $root.NotAfter }
        $certificate = New-SelfSignedCertificate -Type Custom -Subject "CN=$Owner - $Computer" -Signer $root `
            -CertStoreLocation $store -KeyAlgorithm RSA -KeyLength 2048 -HashAlgorithm SHA256 `
            -KeyExportPolicy Exportable -KeyUsage DigitalSignature -NotAfter $until `
            -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.2', '2.5.29.19={text}')
        try {
            $password = New-Password
            $name = ("$Owner - $Computer" -replace '[\\/:*?"<>|]', '_')
            $file = Join-Path $Folder "$name $(Get-Date -Format 'yyyy-MM-dd HHmmss').pfx"
            Export-PfxCertificate -Cert $certificate -FilePath $file -ChainOption EndEntityCertOnly `
                -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
            Save-List (@(Read-List) + "$($certificate.Thumbprint); $Owner, $Computer; $($until.ToString('dd.MM.yyyy'))")
        }
        finally {
            # Ключ пользователя на машине выдающего не нужен.
            Remove-Item "$store\$($certificate.Thumbprint)" -DeleteKey
        }
        "Файл:    $file"
        "Пароль:  $password   (записан только здесь - передайте отдельно от файла)"
        "Срок:    до $($until.ToString('dd.MM.yyyy'))"
        "Скопируйте на сервер: $listFile"
    }
    'revoke' {
        if (-not $Match) { throw 'Нужен -Match: отпечаток или часть подписи (фамилия, компьютер).' }
        $lines = @(Read-List)
        $hit = @($lines | Where-Object { $_ -notmatch '^\s*#' -and $_.IndexOf($Match, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
        if ($hit.Count -eq 0) { throw "Ничего не найдено по «$Match»." }
        if ($hit.Count -gt 1) {
            $hit
            throw "Подходит строк: $($hit.Count). Уточните -Match (например отпечатком) - отзывается по одному."
        }
        Save-List @($lines | Where-Object { $_ -ne $hit[0] })
        "Убрано: $($hit[0])"
        "Скопируйте на сервер: $listFile"
        'Открытые вкладки этого пользователя обрываются только перезапуском службы веба.'
    }
    'list' {
        Read-List | Where-Object { $_.Trim() -and $_ -notmatch '^\s*#' } | ForEach-Object {
            $part = $_ -split ';'
            $until = [datetime]::MinValue
            $known = $part.Count -gt 2 -and [datetime]::TryParseExact($part[2].Trim(), 'dd.MM.yyyy', $null, 'None', [ref]$until)
            [pscustomobject]@{
                'Кто'        = if ($part.Count -gt 1) { $part[1].Trim() } else { '' }
                'До'         = if ($known) { $until.ToString('dd.MM.yyyy') } else { '' }
                'Дней'       = if ($known) { ($until - (Get-Date).Date).Days } else { $null }
                'Отпечаток'  = $part[0].Trim()
            }
        } | Sort-Object 'Дней' | Format-Table -AutoSize
    }
}
