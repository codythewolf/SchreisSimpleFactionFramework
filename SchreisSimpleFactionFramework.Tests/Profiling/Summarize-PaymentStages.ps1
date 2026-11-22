[CmdletBinding()]
param([Parameter(Mandatory)][string]$InputPath,[string]$OutputPath)
$ErrorActionPreference='Stop'
if(!$OutputPath){$OutputPath=Join-Path $InputPath 'payment-stages-summary.json'}
function Median($values){$v=@($values | Sort-Object);if(!$v.Count){throw 'Missing samples'};return $v[[int][math]::Ceiling(($v.Count-1)*0.5)]}
$files=@(Get-ChildItem -LiteralPath $InputPath -Filter 'layout-*-stages-*.json' | Where-Object Name -NotMatch 'pilot')
$cases=@();$measurements=@()
foreach($file in $files){
 $r=Get-Content -LiteralPath $file.FullName -Raw | ConvertFrom-Json
 if(!$r.Completed){throw "Incomplete report: $($file.Name)"}
 $cases += [pscustomobject]@{File=$file.Name;Focus=$r.Focus;Completed=$r.Completed;Players=$r.Players;Factions=$r.Factions;Parcels=$r.Parcels;SoIs=$r.SoIs;Build=$r.Build;Runtime=$r.Runtime;Server=$r.Server;MeasuredUtc=$r.MeasuredUtc;WitnessHeapProbes=@($r.Phases | Where-Object {$_.ProofWitnessHeapProbe})}
 foreach($phase in @($r.Phases | Where-Object PaymentStages)){
  $n=$phase.PaymentStages;$prefix="stages/$n/";$stages=@()
  foreach($stage in $phase.Summary){
   $timeShares=@();$allocationShares=@()
   foreach($capture in $phase.Captures){
    $root=$capture | Where-Object Stage -eq 'payment.total';$part=$capture | Where-Object Stage -eq $stage.Stage
    $timeShares += 100.0*$part.SelfMs/$root.InclusiveMs
    $allocationShares += 100.0*$part.SelfBytes/$root.InclusiveBytes
   }
   $stages += [pscustomobject]@{Stage=$stage.Stage;Calls=$stage.Calls;InclusiveMedianMs=$stage.InclusiveMedianMs;SelfMedianMs=$stage.SelfMedianMs;MedianSelfTimePercent=(Median $timeShares);InclusiveMedianBytes=$stage.InclusiveMedianBytes;SelfMedianBytes=$stage.SelfMedianBytes;MedianSelfAllocationPercent=(Median $allocationShares)}
  }
  $measurements += [pscustomobject]@{Report=$file.Name;State=$phase.State;History=$n;EconomyBytes=$phase.EconomyBytes;WorldBytes=$phase.WorldBytes;LiveTransactions=$phase.LiveTransactions;Receipts=$phase.Receipts;BaselineBefore=($r.Summary | Where-Object Workload -eq ($prefix+'baseline-before'));BaselineAfter=($r.Summary | Where-Object Workload -eq ($prefix+'baseline-after'));ColdLoad=($r.Summary | Where-Object Workload -eq ($prefix+'cold-load-and-initialize'));Stages=$stages;Captures=$phase.Captures;PatchedMethods=$phase.PatchedMethods;CallSites=$phase.CallSites}
 }
}
if($cases.Count -ne 2 -or $measurements.Count -ne 6){throw "Expected two completed cases and six scales, found $($cases.Count)/$($measurements.Count)."}
$result=[ordered]@{SchemaVersion=1;Cases=$cases;Measurements=$measurements;Limits=@('Test-only Harmony call-site wrappers cover Release-inlined methods. Existing delegate callbacks are included in totals but are not individually attributed; unclassified work remains in parent self rows.','Each capture reports inclusive and exclusive (self) time; inclusive rows overlap and must not be summed.','Per-stage medians and median percentages need not sum exactly to the root median or 100 percent.','Three instrumented captures and two uninstrumented three-sample controls per scale, with excluded warmups.','Fixed before/capture/after order permits JIT, cache and GC bias; instrumented times are attribution evidence rather than production latency estimates.','Current-thread allocation is allocation volume, not retained heap; profiler bookkeeping adds small allocations.','StoreData stage measures native register submission, not a native save, disk write or fsync.','No open Coffer sessions. Synthetic retained history; real ledger payment, conservation and revision assertions.','Profiling instrumentation is test-only; the report measures the production build under test.')}
$result | ConvertTo-Json -Depth 22 | Set-Content -LiteralPath $OutputPath
Write-Output "Payment stages: $($cases.Count) completed cases, $($measurements.Count) scales; $OutputPath"