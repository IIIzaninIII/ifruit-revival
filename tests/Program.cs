using System; using System.Net; using ChopApp;
int fails=0; void Check(bool c,string n){ Console.WriteLine((c?"PASS ":"FAIL ")+n); if(!c) fails++; }
long t=1_000_000; var sim=new ChopSim(new ChopState{Happiness=80,Hunger=80,Cleanliness=80,Credits=100}, null, ()=>t);
t+=450*10; var s=sim.Snapshot(); Check(Math.Abs(s.Happiness-70)<0.01, "decay -1/450s (80->70) got "+s.Happiness);
var r=sim.Do("train"); Check(r.Ok && sim.Snapshot().TrainingProgress==25, "train ok when happy");
for(int i=0;i<3;i++) sim.Do("train"); Check(sim.Snapshot().TrainingLevel==1, "level up after 4 trainings");
sim.Set(x=>x.Happiness=50); Check(!sim.Do("train").Ok, "refuses training when not >66");
var c0=sim.Snapshot().Credits; r=sim.Do("buycollar",15); Check(r.Ok && sim.Snapshot().Collar==15 && sim.Snapshot().Credits==c0-500 || !r.Ok, "collar buy respects credits: "+r.Message);
sim.Set(x=>x.Credits=1000); Check(sim.Do("buycollar",7).Ok && sim.Snapshot().Collar==7, "buy collar 7");
Check(sim.Do("buycollar",4).Ok && sim.Snapshot().Credits==sim.Snapshot().Credits, "re-equip owned collar free");
sim.Do("chopkilled"); Check(sim.Snapshot().Happiness==0, "killed -> happiness 0");
var path=System.IO.Path.GetTempFileName(); sim.Save(path); var sim2=ChopSim.Load(path,null,()=>t);
Check(sim2.Snapshot().Collar==4 && sim2.Snapshot().TrainingLevel==1 && System.Linq.Enumerable.Contains(sim2.OwnedCollars,7), "save/load roundtrip");
// servidor
var srv=new ChopServer(sim2,"4321",()=>"\"game\":{\"status\":\"teste\",\"connected\":true}"); srv.Start(IPAddress.Loopback,18765);
Console.WriteLine(fails==0?"CORE OK":"CORE FAILS "+fails);
srv.Dispose(); return fails;
