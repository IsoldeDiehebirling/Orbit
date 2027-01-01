[CmdletBinding()]
param([switch]$Browser,[string]$Only,[switch]$ContinueOnError)
$ErrorActionPreference='Stop'
Push-Location -LiteralPath (Split-Path -Parent $PSScriptRoot)
try{
    Get-ChildItem -LiteralPath web -Filter '*.js' -File | ForEach-Object {
        & node --check $_.FullName
        if($LASTEXITCODE -ne 0){throw ('Script syntax error '+$_.Name)}
    }
    $units=@('geo','cities','solar','history','scopehistory','shelf','quality','prism-score','prism-trend-model','prism-health-model','prism-migration-model')
    $browserTests=@('motion','refine','sizes','clientmotion','connectionmotion','wake','mapmotion','originmotion','plotmotion',
        'commands','observer','pins','insights','lifecycle','duet','choiceextras','polish','link','observelist','watchmap','parallel',
        'constellation','lens340','watchlist340','chronicle','pulse','select340','studio','studiosizes','homeidle','policies','flows31',
        'client','app','analytics','checks','connections','compare','render-memory','background','desktop4','transfer4','transfer4-bridge',
        'tun4','owned4','close4','connect4','native4','routebook','vault4','trace4',
        'map-rest','lan-share','proxy-watch','rule-link','panel-action','rule-merge','udp-check',
        'live-earth','overview43','readiness','standby','scores','process-rules','prism-update','prism-independence','prism-memory51','prism-verge-filter','prism-verge-traffic','prism-linecheck','prism-engine','prism-professional','prism-storage','prism-center','prism-diagnostics',
        'prism-ruleedit','prism-apptraffic','prism-rulelab','prism-compare','prism-connectionlab','prism-report','prism-hub','prism-overview','prism-motion','prism-settings','prism-routes','prism-subs','prism-quick','prism-activity','prism-connect','prism-recovery','prism-recovery769','prism-everyday','prism-globe','prism-mini','prism-smart','prism-trend','prism-health','prism-migration','prism-handoff','prism-ranking','prism-ways','prism-crystal','prism-privacy','prism-clarity','prism-genesis','prism-design77','prism-proof7822','prism-exit7820','prism-exit7821','prism-standby7820','prism-preflight7815')
    $run=$units
    if($Browser -or $Only){$run+=$browserTests}
    if($Only){$run=$run|Where-Object {$_ -in $Only.Split(',')}}
    if(!$run){throw 'No UI suite selected'}
    $failures=@()
    $logFolder=Join-Path $PWD 'build\ui-qa'
    New-Item -ItemType Directory -Path $logFolder -Force|Out-Null
    foreach($name in $run){
        $logFile=Join-Path $logFolder "$name.log"
        $extra=@()
        if($name -eq 'app'){$extra=@('qa-final')}
        if($name -eq 'vault4'){$extra=@('--bridge')}
        & node ("tests\"+$name+".test.cjs") @extra *> $logFile
        if($LASTEXITCODE -ne 0){
            $failures+=$name
            Write-Host "FAIL $name";Get-Content -LiteralPath $logFile -First 4
            if(!$ContinueOnError){throw "$name failed"}
        }else{Write-Host "PASS $name"}
    }
    if($failures.Count){throw ('UI test failures '+($failures -join ', '))}
    Write-Host ('UI suites completed '+$run.Count)
} finally {Pop-Location}
