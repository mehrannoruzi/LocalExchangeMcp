param([string]$Image = 'localexchange-mail:local')

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

$container = docker run --detach --network none --read-only --cap-drop ALL --security-opt no-new-privileges --tmpfs /tmp $Image
try {
    $probe = @'
set -eu
probe() {
    local port="$1" path="$2" status="$3" line
    exec 3<>"/dev/tcp/127.0.0.1/$port"
    printf 'GET %s HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n' "$path" >&3
    read -r line <&3
    echo "$port $path: $line"
    [[ "$line" == HTTP/1.1\ "$status"* ]]
}
case "$1" in
    live) probe 8080 /health/live 200 ;;
    suite)
        test "$(id -u)" = 1654
        dpkg-query -W gss-ntlmssp
        probe 8080 /health/ready 503
        probe 9090 /metrics 200
        grep -E '^mailmcp_active_users(\{\})? 0([[:space:]]|$)' <&3
        probe 8080 /metrics 404
        ;;
esac
'@
    $ready = $false
    for ($attempt = 0; $attempt -lt 15; $attempt++) {
        $PSNativeCommandUseErrorActionPreference = $false
        $result = docker exec $container bash -e -c $probe _ live 2>$null
        $ready = $LASTEXITCODE -eq 0
        $PSNativeCommandUseErrorActionPreference = $true
        if ($ready) {
            $result
            break
        }
        Start-Sleep -Seconds 1
    }
    if (-not $ready) {
        throw 'The isolated image failed its liveness check.'
    }
    docker exec $container bash -e -c $probe _ suite
}
finally {
    docker rm -f $container | Out-Null
}
