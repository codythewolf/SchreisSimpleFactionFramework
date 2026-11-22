[CmdletBinding()]
param([Parameter(Mandatory)][string]$InputPath,[string]$OutputPath)
$ErrorActionPreference='Stop'
if(!$OutputPath){$OutputPath=Join-Path $InputPath 'registry-summary.json'}
function Median($values){$v=@($values | Sort-Object);if($v.Count){return $v[[int][math]::Ceiling(($v.Count-1)*0.5)]}return $null}
function Metric($report,$name){return $report.Summary | Where-Object Workload -eq $name | Select-Object -First 1}
$reports=@(Get-ChildItem -LiteralPath $InputPath -Filter 'layout-*-registry-*.json' | ForEach-Object {
 $r=Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
 if($r.Focus -match '^registry-billing-(paid|insufficient|held)$'){return} # Superseded calendar-restoration pilot.
 [pscustomobject]@{File=$_.Name;Data=$r}
})
$matrix=@();$history=@();$billing=@();$cycles=@();$archives=@();$cases=@()
foreach($entry in $reports){
 $r=$entry.Data;$cases += [pscustomobject]@{Report=$entry.File;Completed=$r.Completed;Layout=$r.Layout;CurrencyProfile=$r.CurrencyProfile;Focus=$r.Focus;Players=$r.Players;Factions=$r.Factions;Parcels=$r.Parcels;Subplots=$r.Subplots;SoIs=$r.SoIs;SetupSeconds=$r.SetupSeconds;Runtime=$r.Runtime;Server=$r.Server;MeasuredUtc=$r.MeasuredUtc}
 $states=@($r.Phases | Where-Object { $_.RegistryState -match '^registry/(16|24)/(\d+)/(live|archived|mixed)/$' })
 foreach($group in ($states | Group-Object {($_.RegistryState -split '/')[1..2] -join '/'})){
  $pieces=$group.Name -split '/';$online=[int]$pieces[0];$size=[int]$pieces[1];$values=[ordered]@{Report=$entry.File;Layout=$r.Layout;CurrencyProfile=$r.CurrencyProfile;Online=$online;SyntheticHistory=$size}
  foreach($state in @('live','archived','mixed')){
   $prefix="registry/$online/$size/$state/";$p=$group.Group | Where-Object RegistryState -eq $prefix
   $base=$prefix+"online-$online/"
   $save=$r.Phases | Where-Object NativeSave -eq $prefix
   $counterIndex=[array]::IndexOf($states,$p)*3
   $values[$state]=[pscustomobject]@{
    EconomyBytes=$p.EconomyBytes;FactionBytes=$p.FactionBytes;ParcelBytes=$p.ParcelBytes;ArchiveBytes=$p.ArchiveBytes;LiveTransactions=$p.LiveTransactions;Receipts=$p.Receipts;Batches=$p.Batches;Pending=$p.Pending;Review=$p.Review;Held=$p.Held
    Payment=(Metric $r ($base+'ledger-payment'));PaymentWithViews=(Metric $r ($base+"payment-with-$online-viewers"));LedgerRead=(Metric $r ($base+'ledger-read'));CofferRefresh=(Metric $r ($base+"coffer-refresh-$online"))
    Snapshot=(Metric $r ($base+'economy-snapshot'));ServiceReload=(Metric $r ($prefix+'reload-services'));AuditFirst=(Metric $r ($prefix+'audit-first-lookup'));AuditRepeated=(Metric $r ($prefix+'audit-repeated-lookup'));HistoryPage=(Metric $r ($prefix+'history-page-20'))
    NativeSaveMedianMs=(Median $save.Milliseconds);NativeSaveSamples=$save.Milliseconds
    Counters=@($r.Counters | Select-Object -Skip $counterIndex -First 3)
   }
  }
  if($r.Focus -eq 'registry-matrix'){$matrix += [pscustomobject]$values}else{$history += [pscustomobject]$values}
 }
 foreach($a in @($r.Summary | Where-Object {$_.Workload -match '/archive-batch-'})){
  $archives += [pscustomobject]@{Report=$entry.File;Workload=$a.Workload;Count=$a.Count;MedianMs=$a.MedianMs;MaxMs=$a.MaxMs;MedianAllocatedBytes=$a.MedianAllocatedBytes;Gen0=$a.Gen0;Gen1=$a.Gen1;Gen2=$a.Gen2}
 }
 if($r.Focus -match '^registry-billing-(paid|insufficient|held)-(live|archived|mixed)$'){
  $mode=$Matches[1];$state=$Matches[2];$p=$r.Phases | Where-Object RegistryState -eq "billing/$mode/$state";$save=$r.Phases | Where-Object NativeSave -eq "billing/$mode/$state"
  $billing += [pscustomobject]@{Report=$entry.File;Mode=$mode;State=$state;Cutoff=(Metric $r "registry/billing/$mode/$state/monthly-cutoff/$mode");Delivery=(Metric $r "registry/billing/$mode/$state/held-delivery/unfreeze");EconomyBytes=$p.EconomyBytes;Receipts=$p.Receipts;NativeSaveMedianMs=(Median $save.Milliseconds);Outcome=@($r.Phases | Where-Object {$_.BillingMode})}
 }
 if($r.Focus -eq 'registry-cycles'){
  foreach($p in @($r.Phases | Where-Object {$_.RegistryState -match '^cycle-\d+$'})){
   $n=[int]($p.RegistryState -replace 'cycle-','');$save=$r.Phases | Where-Object NativeSave -eq "cycle-$n"
   $cycles += [pscustomobject]@{Cycle=$n;Receipts=$p.Receipts;LiveTransactions=$p.LiveTransactions;EconomyBytes=$p.EconomyBytes;ArchiveBytes=$p.ArchiveBytes;Batches=$p.Batches;Payment=(Metric $r "registry/cycle-$n/payment");Read=(Metric $r "registry/cycle-$n/ledger-read");NativeSaveMedianMs=(Median $save.Milliseconds)}
  }
 }
}
$result=[ordered]@{SchemaVersion=1;ExpectedCases=20;Reports=$cases.Count;AllCompleted=($cases.Count -eq 20 -and @($cases | Where-Object {!$_.Completed}).Count -eq 0);Cases=$cases;Matrix=$matrix;History=$history;Billing=$billing;Cycles=$cycles;ArchiveBatches=$archives;Limits=@('Synthetic historical payments; real measured service operations.','Live/archived restore matching starting balances; mixed includes additional operational work.','Fixed state order and small sample counts; upper samples are not stable tail estimates.','Native SaveNow completion includes other native world work; no filesystem-fsync claim.','Service reload is not cold host startup; disk caches are not forcibly cleared.','First archive batch 256, later batches 1024; register shrinks between samples.','Archive byte counts include only batches referenced by each control snapshot.','Allocation volume is not retained memory or a leak test.','Large-history sweep uses layout 1 and three currencies; not every large-size cross-product.','No live-player capacity or rendering claim.')}
$result | ConvertTo-Json -Depth 18 | Set-Content -LiteralPath $OutputPath
Write-Output "Registry summary: $($cases.Count)/20 reports; all completed: $($result.AllCompleted); $OutputPath"
