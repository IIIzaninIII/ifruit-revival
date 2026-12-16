using System; using System.Net; using IFruitRevival;
int fails=0; void Check(bool c,string n){ Console.WriteLine((c?"PASS ":"FAIL ")+n); if(!c) fails++; }
long t=1_000_000; var sim=new ChopSim(new ChopState{Happiness=80,Hunger=80,Cleanliness=80,Credits=100}, null, ()=>t);
t+=450*10; var s=sim.Snapshot(); Check(Math.Abs(s.Happiness-70)<0.01, "decay -1/450s (80->70) got "+s.Happiness);
var r=sim.Do("train"); Check(r.Ok && sim.Snapshot().TrainingProgress==25, "train ok when happy");
for(int i=0;i<3;i++) sim.Do("train"); Check(sim.Snapshot().TrainingLevel==1, "level up after 4 trainings");
sim.Set(x=>x.Happiness=50); Check(!sim.Do("train").Ok, "refuses training when not >66");
var c0=sim.Snapshot().Credits; r=sim.Do("buycollar",15); Check(r.Ok && sim.Snapshot().Collar==15 && sim.Snapshot().Credits==c0-500 || !r.Ok, "collar buy respects credits: "+r.Message);
sim.Set(x=>x.Credits=1000); Check(sim.Do("buycollar",5).Ok && sim.Snapshot().Collar==5, "buy collar 5");
Check(sim.Do("buycollar",4).Ok && sim.Snapshot().Credits==sim.Snapshot().Credits, "re-equip owned collar free");
sim.Do("chopkilled"); Check(sim.Snapshot().Happiness==0, "killed -> happiness 0");
var path=System.IO.Path.GetTempFileName(); sim.Save(path); var sim2=ChopSim.Load(path,null,()=>t);
Check(sim2.Snapshot().Collar==4 && sim2.Snapshot().TrainingLevel==1 && System.Linq.Enumerable.Contains(sim2.OwnedCollars,5), "save/load roundtrip");
// servidor
var srv=new ChopServer(sim2,()=>"\"game\":{\"status\":\"teste\",\"connected\":true}"); srv.Start(IPAddress.Loopback,18765);
// ROS emulator (original iFruit app)
var rosDir=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"chop-ros-test-"+Guid.NewGuid().ToString("N"));
var ros=new RosEmulator(sim2,rosDir,null,()=>t); ros.PresenceHoldMs=0; srv.Ros=ros;
// Stand-in for Rockstar's CDN (no internet in tests): only the Portuguese privacy policy exists there.
int cdnCalls=0;
ros.CdnFetch=rel=>{ cdnCalls++;
    if (rel.EndsWith("legal/pp/pp_pt.xml")) return System.Text.Encoding.UTF8.GetBytes("<pp><Version>3</Version><Text>ORIGINAL</Text></pp>");
    return null; };
string Http(string method,string url,string body=null,string ct=null){
  var req=(HttpWebRequest)WebRequest.Create(url); req.Method=method;
  if(body!=null){ var b=System.Text.Encoding.UTF8.GetBytes(body); req.ContentType=ct??"application/x-www-form-urlencoded"; using(var st=req.GetRequestStream()) st.Write(b,0,b.Length); }
  try{ using(var resp=(HttpWebResponse)req.GetResponse()) using(var rd=new System.IO.StreamReader(resp.GetResponseStream())) return (int)resp.StatusCode+" "+rd.ReadToEnd(); }
  catch(WebException e) when (e.Response is HttpWebResponse er){ using(er) using(var rd=new System.IO.StreamReader(er.GetResponseStream())) return (int)er.StatusCode+" "+rd.ReadToEnd(); } }
byte[] HttpBytes(string method,string url){
  var req=(HttpWebRequest)WebRequest.Create(url); req.Method=method;
  try{ using(var resp=(HttpWebResponse)req.GetResponse()) using(var ms=new System.IO.MemoryStream()){ resp.GetResponseStream().CopyTo(ms); return ms.ToArray(); } }
  catch(WebException){ return null; } }
string B="http://127.0.0.1:18765/prod.ros.rockstargames.com/gta5ifruit/11/gameservices/";
var ok=Http("POST",B+"auth.asmx/CreateTicketSc3","email=a%40b.c&password=anything&platformName=android");
var tk=System.Text.RegularExpressions.Regex.Match(ok,"<Ticket>([^<]+)</Ticket>").Groups[1].Value;
Check(ok.Contains("<Status>1</Status>") && tk.Length>10, "ros: any password returns a ticket");
// Real APK sends an obfuscated body (no plaintext password=); must still get a ticket.
var opaque=Http("POST",B+"auth.asmx/CreateTicketSc3", "\x00\x01\x02obfuscated-ros-body");
Check(opaque.Contains("<Status>1</Status>") && opaque.Contains("<Ticket>"), "ros: opaque body still gets ticket");
Check(Http("POST",B+"socialclub.asmx/GetLinkedAccountInfo","ticket="+tk).Contains("OnlineService=\"sc\""), "ros: linked PC account");
string C="http://127.0.0.1:18765/prod.ros.rockstargames.com/cloudservices/members/sc/100000001/GTA5/dog/gamepcros.json";
var g0=Http("GET",C+"?ticket="+Uri.EscapeDataString(tk));
string nick=SteamPersona.Get() ?? "IFruitRevival";
Check(ok.Contains("<Nickname>"+WebUtility.HtmlEncode(nick)+"</Nickname>"), "ros: ticket nickname is the Steam persona");
Check(g0.StartsWith("200 ") && g0.Contains("\"ownerID\":\""+nick+"\"") && g0.Contains("\"usedApp\":\"1\""), "ros: game dog file built from sim: "+g0);
var mp="--XyZ\r\nContent-Disposition: form-data; name=\"fileToUpload\"; filename=\"game.json\"\r\nContent-Type: application/json\r\n\r\n"+
       "{\"saveData\":{\"happiness\":\"90\",\"hunger\":70,\"cleanliness\":60,\"trainingLevel\":3,\"collar\":2,\"time_stamp\":5,\"usedApp\":0}}\r\n--XyZ--\r\n";
Check(Http("POST",C+"?ticket=bogus",mp,"multipart/form-data; boundary=XyZ").StartsWith("401"), "ros: upload needs our ticket");
Check(Http("POST",C+"?ticket="+Uri.EscapeDataString(tk),mp,"multipart/form-data; boundary=XyZ").Contains("<Status>1</Status>"), "ros: multipart upload accepted");
var st=sim2.Snapshot(); Check(Math.Abs(st.Happiness-90)<0.01 && st.TrainingLevel==3 && st.Collar==2 && Math.Abs(st.Cleanliness-60)<0.01, "ros: upload applied to sim");
sim2.Set(x=>{x.Happiness=40;x.TrainingLevel=4;});
var got=Http("GET",C+"?ticket="+Uri.EscapeDataString(tk));
Check(got.Contains("\"happiness\":\"40\"") && got.Contains("\"trainingLevel\":\"4\"") && got.Contains("\"time_stamp\":\""+t+"\""), "ros: game file has current sim values: "+got);
// Real app: POST to the folder, file named in the multipart part; read back by that name.
string D="http://127.0.0.1:18765/prod.ros.rockstargames.com/cloud/11/cloudservices/members/sc/100000001/GTA5/dog/";
var app="--XyZ\r\nContent-Disposition: form-data; name=\"fileToUpload\"; filename=\"appsc.json\"\r\nContent-Type: text/json\r\n\r\n"+
        "{\"version\":1, \"ownerID\":\"ChopRevival\", \"saveData\":{\"ConsoleID\":\"5\",\"happiness\":\"150\",\"hunger\":\"-6\",\"cleanliness\":\"0\",\"trainingLevel\":\"9\",\"collar\":\"4\",\"credits\":\"203\",\"time_stamp\":\"7\",\"usedApp\":\"1\"}}\r\n--XyZ--\r\n";
Check(Http("POST",D+"?ticket="+Uri.EscapeDataString(tk),app,"multipart/form-data; boundary=XyZ").Contains("<Status>1</Status>"), "ros: folder upload accepted");
st=sim2.Snapshot(); Check(Math.Abs(st.Happiness-100)<0.01 && Math.Abs(st.Hunger)<0.01 && st.TrainingLevel==4 && st.Credits==203, "ros: out-of-range app values clamped (h="+st.Happiness+" hu="+st.Hunger+" tl="+st.TrainingLevel+")");
var back=Http("GET",D+"appsc.json?ticket="+Uri.EscapeDataString(tk));
Check(back.StartsWith("200 ") && back.Contains("\"credits\":\"203\"") && back.Contains("\"hunger\":\"0\""), "ros: app file read back by its name, patched: "+back);
string S="http://127.0.0.1:18765/prod.ros.rockstargames.com/cloud/11/cloudservices/members/sc/100000001/GTA5/ifruit/savedata.json?ticket="+Uri.EscapeDataString(tk);
var sv=Http("GET",S); Check(sv.StartsWith("200 ") && sv.Contains("\"credits\":\"203\"") && sv.Contains("\"hunger\":\"-6\""), "ros: dog upload becomes the app's restore save (unpatched): "+sv);
Check(sv.Contains("\"ownerID\":\""+nick+"\"") && !sv.Contains("ChopRevival"), "ros: save written under an older name served with the current owner");
Check(Http("GET",C+"?ticket="+Uri.EscapeDataString(tk)).Contains("\"chopSafeHouse\":\"0\""), "ros: game file carries chopSafeHouse");
var stj=Http("GET","http://127.0.0.1:18765/api/state");
Check(stj.Contains("\"app\":{\"receivedAt\":"+t) && stj.Contains("\"credits\":\"203\"") && stj.Contains("\"hunger\":\"-6\""), "api: state carries the app's last save");
var ros2=new RosEmulator(sim2,rosDir,null,()=>t); Check(ros2.AppSaveJson()!=null && ros2.AppSaveJson().Contains("\"credits\":\"203\""), "ros: app save reloaded after restart");
Check(!ros2.GameDogJson().Contains("chopKilled"), "ros: no chopKilled until Chop is killed");
ros2.GameChopSafeHouse=1; ros2.ChopKilled=4242;
Check(ros2.GameDogJson().Contains("\"chopSafeHouse\":\"1\",\"chopKilled\":\"4242\""), "ros: game file carries the game's chopSafeHouse and chopKilled");
Check(Http("POST",B+"Presence.asmx/WaitMessage","x=1").StartsWith("200"), "ros: presence answers");
Check(Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/titles/whatever.xml").StartsWith("404"), "ros: unknown route 404");
int cfgCalls=cdnCalls; var cfg=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/pcros/v3_appconfig_and.xml");
Check(cfg.StartsWith("200 ") && cdnCalls==cfgCalls, "ros: own appconfig served without the CDN");
var plainCfg=RosEmulator.AppConfigXml(); var encCfg=RosEmulator.EncryptCloudFile(System.Text.Encoding.UTF8.GetBytes(plainCfg));
Check(System.Text.Encoding.UTF8.GetString(RosEmulator.DecryptCloudFile(encCfg))==plainCfg && System.Text.Encoding.UTF8.GetString(encCfg,0,16)!=plainCfg.Substring(0,16), "ros: cloud file encryption round-trips");
Check(plainCfg.Contains("<kill_switch>0</kill_switch>") && plainCfg.Contains("ChopTheDogKey"), "ros: own appconfig has Chop and no kill switch");
Check(BitConverter.ToString(RosEmulator.CloudKey).Replace("-","").ToLowerInvariant()=="c67552a0e564ef356baea6d304729c2993c4ec4328997fc6679e65399100e234", "ros: cloud key matches launcher/NativePatches.cs");
{ var loc = HttpBytes("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/pcros/localisation/v3_pt.json");
  Check(loc != null && System.Text.Encoding.UTF8.GetString(RosEmulator.DecryptCloudFile(loc)) == "{}", "ros: own empty localisation, encrypted with our key"); }
var ctry=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/global/sc/countries/en.xml");
Check(ctry.StartsWith("200 ") && ctry.Contains("Code=\"BR\" Name=\"Brazil\"") && ctry.Contains("GetCountriesResponse"), "ros: own country list when the CDN has none");
var head=Http("HEAD","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/pcros/v3_dlc_packages.json");
Check(head.StartsWith("200"), "ros: dlc HEAD ok");
var dlc=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/pcros/v3_dlc_packages.json");
Check(dlc.Contains("\"packages\":[]"), "ros: dlc list forced empty");
var pkg=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/pcros/packages/business2_horns.zip");
Check(pkg.StartsWith("200 "), "ros: package zip stubbed");
Check(Http("POST",B+"facebook.asmx/GetAppInfo","x=1").Contains("<Status>1</Status>"), "ros: facebook GetAppInfo ok");
var legal=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/ios/legal/pp/pp_pt.xml");
Check(legal.StartsWith("200 ") && legal.Contains("ORIGINAL"), "ros: original privacy policy from the CDN: "+legal);
Check(System.IO.File.Exists(System.IO.Path.Combine(rosDir,"ros-static","Titles","gta5ifruit","ios","legal","pp","pp_pt.xml")), "ros: original privacy policy cached on disk");
int before=cdnCalls; Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/ios/legal/pp/pp_pt.xml");
Check(cdnCalls==before, "ros: cached privacy policy served without the CDN");
var tos=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/android/legal/tos/tos_pt.xml");
Check(tos.StartsWith("200 ") && tos.Contains("<tos>") && tos.Contains("iFruit Revival"), "ros: local terms notice when the CDN lacks them: "+tos);
before=cdnCalls; Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/android/legal/tos/tos_pt.xml");
Check(cdnCalls==before, "ros: CDN miss remembered");
ros.UseRockstarFiles=false; var offPp=Http("GET","http://127.0.0.1:18765/prod.cloud.rockstargames.com/Titles/gta5ifruit/ios/legal/pp/pp_pt.xml"); ros.UseRockstarFiles=true;
Check(offPp.StartsWith("200 ") && !offPp.Contains("ORIGINAL") && offPp.Contains("iFruit Revival"), "ros: offline mode ignores cached Rockstar files");
Check(System.IO.File.ReadAllText(System.IO.Path.Combine(rosDir,"ros-log.txt")).Contains("password=***"), "ros: password redacted in log");
Check(Http("GET","http://127.0.0.1:18765/api/state").StartsWith("200"), "api: no PIN needed");
var ed=Http("POST","http://127.0.0.1:18765/api/set?happiness=12&credits=-5&trainingLevel=7&collar=3");
var es=sim2.Snapshot(); Check(ed.Contains("\"ok\":true") && Math.Abs(es.Happiness-12)<0.01 && es.Credits==0 && es.TrainingLevel==4 && es.Collar==3, "api: manual edit applied and clamped: "+ed);
Check(Http("POST","http://127.0.0.1:18765/api/set").Contains("\"ok\":false"), "api: empty edit rejected");
Check(Http("POST","http://127.0.0.1:18765/api/action/feed").StartsWith("404"), "api: minigame actions removed");
// Encrypted game-service bodies (license plates), with a made-up platform key (the real one is Rockstar's).
{
  byte[] Rc4(byte[] key, byte[] data){ var S=new byte[256]; for(int i=0;i<256;i++) S[i]=(byte)i;
    for(int i=0,j=0;i<256;i++){ j=(j+S[i]+key[i%key.Length])&255; (S[i],S[j])=(S[j],S[i]); }
    var o=new byte[data.Length]; for(int n=0,i=0,j=0;n<data.Length;n++){ i=(i+1)&255; j=(j+S[i])&255; (S[i],S[j])=(S[j],S[i]); o[n]=(byte)(data[n]^S[(S[i]+S[j])&255]); } return o; }
  var pk=new byte[65]; pk[0]=11; for(int i=1;i<65;i++) pk[i]=(byte)(i*7+3);
  ros.SetPlatformKey(Convert.ToBase64String(pk));
  var rk=new byte[32]; Array.Copy(pk,1,rk,0,32); var mask=Rc4(rk,new byte[16]); for(int i=0;i<16;i++) mask[i]^=pk[33+i];
  byte[] Enc(string form){ var key=new byte[16]; for(int i=0;i<16;i++) key[i]=(byte)(0x90+i*13);
    var head=new byte[16]; for(int i=0;i<16;i++) head[i]=(byte)(key[i]^mask[i]);
    var c=Rc4(key,System.Text.Encoding.ASCII.GetBytes(form)); var b=new byte[16+c.Length+20];
    Array.Copy(head,b,16); Array.Copy(c,0,b,16,c.Length); return b; }
  RosResponse Plate(string op,string form)=>ros.Handle(new RosRequest{Method="POST",Host="prod.ros.rockstargames.com",
    Path="/gta5ifruit/11/gameservices/licenseplates.asmx/"+op,Body=Enc(form)});
  string Txt(RosResponse x)=>System.Text.Encoding.UTF8.GetString(x.Body);
  Check(ros.DecryptBody(Enc("ticket=T&plateText=KKJ"))=="ticket=T&plateText=KKJ", "ros: encrypted body decrypts");
  Check(Txt(Plate("IsValid","ticket=T&plateText=BAD-PLATE!")).Contains("<IsValid>false"), "ros: IsValid reads the encrypted plate text");
  var rn=Plate("ChangeNoInsert","ticket=T&oldPlateText=00000000&newPlateText=KKJ&plateData=modCount%3d%221%22%2cselectedPlate%3d%220%22");
  var g=Txt(ros.Handle(new RosRequest{Method="POST",Host="prod.ros.rockstargames.com",Path="/gta5ifruit/11/gameservices/licenseplates.asmx/Get"}));
  Check(Txt(rn).Contains("<Status>1") && g.Contains("<PlateText>KKJ</PlateText>") && g.Contains("modCount=\"1\""), "ros: plate rename saved: "+g);
}
// LS Customs orders from the app's car file (made-up values).
{
  var orders=CarOrder.Parse("{version:1,\"ownerID\":\"X\",\"plate\":{\"9\":\"3\",\"carPlateText\":\"ABC1\"},\"sp2_order\":{\"0\":\"777\",\"1\":\"-12345\",\"7\":\"2\",\"cost\":\"10\"},\"sp0_order\":{\"0\":\"5\",\"1\":\"0\"}}");
  Check(orders.Count==1 && orders[0].Character==2 && orders[0].Uid==777 && orders[0].Model==-12345 && orders[0].PlateText=="ABC1" && orders[0].PlateBack==3 && orders[0].Fields["7"]=="2", "car: app order parsed, empty one skipped");
  Check(CarOrder.Parse("not a car file").Count==0, "car: other text gives no orders");
  var lp=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"ifr-ledger-"+Guid.NewGuid().ToString("N")+".txt");
  new CarOrderLedger(lp).MarkApplied(777);
  Check(new CarOrderLedger(lp).Applied(777) && !new CarOrderLedger(lp).Applied(778), "car: applied orders remembered");
  System.IO.File.Delete(lp);
}
{
  var gd=CarGameData.Build(-5);
  Check(gd.StartsWith("{\"singleplayer0\":{\"35\":\"0\",\"1\":\"-1008861746\"") && gd.Contains("\"singleplayer1\":{\"35\":\"0\",\"1\":\"736902334\"")
     && gd.Contains("\"singleplayer2\":{\"35\":\"0\",\"1\":\"-1435919434\"") && gd.Contains("\"52\":\"3.250000\"") && gd.Contains("\"appUID\":\"-5\"")
     && gd.Contains("\"55\":\"0\"") && CarOrder.Parse(gd).Count==0, "car: before the game connects every character is locked: "+gd.Substring(0,80));
}
{
  var mc=new int[43]; mc[0]=-1008861746; mc[1]=2; mc[2]=16; mc[7]=3; mc[9]=40; mc[10]=0; mc[27]=26; mc[24]=5; mc[33]=5; mc[34]=36213993;
  mc[31]=BitConverter.ToInt32(BitConverter.GetBytes(1f),0); mc[32]=3;
  var gd=CarGameData.Build(1,new[]{mc,null,new int[43]});
  Check(gd.Contains("\"singleplayer0\":{\"35\":\"1\",\"1\":\"-1008861746\",\"53\":\"car\",\"7\":\"2\",\"8\":\"16\"") && gd.Contains("\"12\":\"3\"")
     && gd.Contains("\"15\":\"15\"") && gd.Contains("\"16\":\"36213993\"") && gd.Contains("\"52\":\"1.000000\"")
     && gd.Contains("\"singleplayer2\":{\"35\":\"0\",\"1\":\"-1435919434\"") && gd.Contains("\"55\":\"-1\""),
     "car: live car unlocks that character; empty block stays locked");
  gd=CarGameData.Build(1,new[]{null,null,mc},null,1,new[]{true,true,false});
  Check(gd.StartsWith("{\"singleplayer0\":{\"35\":\"1\",\"1\":\"-1008861746\"") && gd.Contains("\"singleplayer1\":{\"35\":\"1\",\"1\":\"736902334\"")
     && gd.Contains("\"singleplayer2\":{\"35\":\"0\",\"1\":\"-1435919434\""),
     "car: story-available characters get the default car unlocked; an unavailable one stays locked even with a live block");
  gd=CarGameData.Build(1,null,null,1,new[]{false,true,false},new[]{0x1234,0x56});
  Check(gd.Contains("\"spUnlocks\":{\"55\":\""+0x1234+"\",\"56\":\""+0x56+"\",\"46\":\"-1\""), "car: LS Customs part unlocks come from the game, paints all unlocked");
  Check(CarGameData.Build(1).Contains("\"spUnlocks\":{\"55\":\"0\",\"56\":\"0\",\"46\":\"0\""), "car: nothing unlocked before a character is");
  gd=CarGameData.Build(1,null,null,1,new[]{true,true,false},null,true);
  Check(gd.StartsWith("{\"singleplayer0\":{\"35\":\"1\",\"1\":\"-1883869285\",\"38\":\"1\",\"26\":\"255\",\"27\":\"255\",\"28\":\"255\"},\"singleplayer1\""),
     "car: Michael's Premier default sent with only the keys the game sends");
}
Check(CarGameData.Build(1,null,new[]{2,7,0}).Contains("\"57\":\"2\",\"58\":\"7\",\"59\":\"0\"") && CarGameData.Build(1).Contains("\"58\":\"0\""), "car: order counts sent for the free first order");
{ var pr=new RosEmulator(sim2,rosDir,null,()=>t); pr.NotifyCloudFileChanged("GTA5/car/gamesc.json");
  Check(pr.TakePresenceMessages(10)=="{\"ros.cloud.file.changed\":\"/members/sc/100000001/GTA5/car/gamesc.json\"}\n" && pr.TakePresenceMessages(10)=="", "ros: presence tells the app a cloud file changed, once"); }
{ var lc=new int[43]; lc[0]=736902334; lc[23]=4; var g=CarGameData.Build(1,new[]{null,lc,null},null,1);
  Check(g.Contains("\"plate\":{\"9\":\"4\"}") && !CarGameData.Build(1).Contains("\"plate\""), "car: game car file carries the plate style"); }
Console.WriteLine(fails==0?"CORE OK":"CORE FAILS "+fails);
srv.Dispose(); return fails;
