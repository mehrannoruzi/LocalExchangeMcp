$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($env:MAILMCP_DEV_CERTIFICATE_PASSWORD)) {
    throw 'Set MAILMCP_DEV_CERTIFICATE_PASSWORD in this process before generating certificates.'
}

$directory = Join-Path $PSScriptRoot '../artifacts/dev-certs'
New-Item -ItemType Directory -Force -Path $directory | Out-Null
$certificates = @{
    'signing' = [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature
    'encryption' = [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyEncipherment
    'dp' = [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::KeyEncipherment -bor
        [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DataEncipherment
}
foreach ($name in $certificates.Keys) {
    $path = Join-Path $directory "$name.pfx"
    if (Test-Path -LiteralPath $path) {
        throw "A certificate already exists at $path."
    }
}
foreach ($name in $certificates.Keys) {
    $key = [System.Security.Cryptography.RSA]::Create(3072)
    try {
        $request = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
            "CN=localexchange-mail-dev-$name", $key, [System.Security.Cryptography.HashAlgorithmName]::SHA256,
            [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
        $request.CertificateExtensions.Add(
            [System.Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new($certificates[$name], $true))
        $now = [DateTimeOffset]::UtcNow
        $certificate = $request.CreateSelfSigned($now.AddMinutes(-5), $now.AddDays(30))
        try {
            $content = $certificate.Export(
                [System.Security.Cryptography.X509Certificates.X509ContentType]::Pkcs12,
                $env:MAILMCP_DEV_CERTIFICATE_PASSWORD)
            [System.IO.File]::WriteAllBytes((Join-Path $directory "$name.pfx"), $content)
        }
        finally {
            $certificate.Dispose()
        }
    }
    finally {
        $key.Dispose()
    }
}
Write-Output "Development certificates generated in $directory"
