[CmdletBinding()]
param([Parameter(Mandatory)][string]$InputPath,[Parameter(Mandatory)][string]$OutputPath)
$ErrorActionPreference='Stop'
function Stats($values){$v=@($values | Sort-Object);if(!$v.Count){throw 'Missing samples'}; [pscustomobject]@{Count=$v.Count;Median=$v[[int][math]::Ceiling(($v.Count-1)*.5)];Min=$v[0];Max=$v[-1]}}
$r=Get-Content (Join-Path $InputPath 'sustained-final.json') -Raw | ConvertFrom-Json
$restart=Get-Content (Join-Path $InputPath 'sustained-restart.json') -Raw | ConvertFrom-Json
$case=Get-Content (Join-Path $InputPath 'layout-1-currency-3-sustained.json') -Raw | ConvertFrom-Json
if(!$r.Completed -or !$restart.Completed -or !$case.Completed -or $r.Pilot -or $restart.Pilot){throw 'Expected completed full workload and restart reports'}
$states=@(foreach($state in @('live','archived')){
 $q=@($r.Queue | Where-Object Workload -eq ($state+'/payment'))
 $w=@($r.Windows | Where-Object State -eq $state | Sort-Object Window)
 if($q.Count -ne 60 -or $w.Count -ne 6){throw 'Expected sixty payments in six windows per state'}
 $early=($w[0..2].MedianMs | Measure-Object -Average).Average
 $late=($w[3..5].MedianMs | Measure-Object -Average).Average
 $m=@($r.Memory | Where-Object {$_.Point.StartsWith($state+'/') -and $_.FullGc})
 $billing=@($r.Queue | Where-Object Workload -eq ($state+'/monthly-cutoff'))
 if($billing.Count -ne 1){throw 'Expected one full monthly batch per state'}
 [pscustomobject]@{State=$state;Payments=(Stats $q.BodyMs);FollowingProbeMs=(Stats $q.FollowingProbeMs);NativeBusyMaxMs=($q.Ticks.BusyTime.MaxMs | Measure-Object -Maximum).Maximum;
  PaymentAllocationBytes=$null;
  EarlyWindowMedianMeanMs=$early;LateWindowMedianMeanMs=$late;LateToEarlyRatio=$late/$early;Windows=$w;
  Billing=$billing[0];BatchedCutoff=@($r.BillingCutoffs | Where-Object State -eq $state)[0];
  BillingBatchTimes=Stats @($r.BillingBatches | Where-Object Day -eq @($r.BillingCutoffs | Where-Object State -eq $state)[0].Day | ForEach-Object Ms);
  BillingCounts=($case.Phases | Where-Object SustainedBilling -eq $state);
  FullGcMemory=$m;PostGcManagedDeltaBytes=$m[-1].ManagedBytes-$m[0].ManagedBytes;
  NativeSaves=@($case.Phases | Where-Object SustainedSave -eq $state);IdleTicks=@($case.Phases | Where-Object SustainedIdleTicks -eq $state)}
})
# Allocation comes from the actual operation samples, not tick totals or retained heap.
foreach($row in $states){$samples=@($case.Samples | Where-Object Workload -eq ($row.State+'/payment'));$row.PaymentAllocationBytes=Stats $samples.AllocatedBytes}
[xml]$trx=Get-Content (Join-Path $InputPath 'profiling.trx') -Raw
if($trx.TestRun.ResultSummary.Counters.total -ne 2 -or $trx.TestRun.ResultSummary.Counters.passed -ne 2){throw 'Stability test stages did not both pass'}
[ordered]@{SchemaVersion=2;Runtime=$case.Runtime;Server=$case.Server;Build=$case.Build;MeasuredUtc=$case.MeasuredUtc;Seconds=$r.Seconds;Players=$case.Players;Online=24;Factions=$case.Factions;Parcels=$case.Parcels;SoIs=$case.SoIs;SeededHistory=$r.History;States=$states;Memory=$r.Memory;Restart=$restart;
 Limits=@('Correctness passed is distinct from latency/queue-pause acceptance. No performance threshold is silently inferred.','Median is the upper-middle observation for even counts; extrema are observed values, not guaranteed bounds.','Native work runs on the server task queue; the following probe measures head-of-line delay.','Atlas controls ticks; no rendered clients, real network latency, continuous live server or overnight leak claim.','Periodic explicit full GC diagnostics perturb following workload behavior; memory also grows with legitimate new records.','The archived phase follows the live phase in the same world. It has additional real activity and bills, so it is not an identical-history archival A/B comparison.','Native save completion does not establish filesystem fsync.')} | ConvertTo-Json -Depth 24 | Set-Content -LiteralPath $OutputPath
$states | Select-Object State,@{n='PaymentMedianMs';e={$_.Payments.Median}},LateToEarlyRatio,@{n='MonthlyMs';e={$_.BatchedCutoff.ElapsedMs}},PostGcManagedDeltaBytes | Format-Table -AutoSize
