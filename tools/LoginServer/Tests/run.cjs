// Started by Build.ps1 -Check. Runs the new BackendServer.exe in a temporary folder, never on a player's own files.
const fs=require("fs"),os=require("os"),path=require("path"),{spawn}=require("child_process");
const out=process.argv[2], delay=n=>new Promise(r=>setTimeout(r,n));
// Not spawnSync: the server waits whenever nobody reads its log.
async function test(file,options){
 const code=await new Promise(r=>spawn(process.execPath,[path.join(__dirname,file)],{stdio:"inherit",timeout:60000,...options}).on("exit",r));
 if(code!==0) throw Error(file+" failed");
}
async function withServer(build,work){
 const dir=fs.mkdtempSync(path.join(os.tmpdir(),"livenite-login-"));
 for(const name of ["BackendServer.exe","Config","CloudStorage"]) fs.cpSync(path.join(out,name),path.join(dir,name),{recursive:true});
 fs.mkdirSync(path.join(dir,"profiles"));
 // As LiveNite writes it for a match of The Device.
 const settings=path.join(dir,"Config","config.ini");
 fs.writeFileSync(settings,fs.readFileSync(settings,"utf8").replace(/^playlist=.*$/m,"playlist=Playlist_Fritter_64"));
 const env={...process.env,LOCALAPPDATA:dir,LIVENITE_HOST:"yes",LIVENITE_PLAYER:"Alice",LIVENITE_BUILD:build,
  LIVENITE_PEER:"",LIVENITE_RADMIN:"",LIVENITE_CALENDAR:path.join(dir,"test.calendar"),LIVENITE_LOCKERS:path.join(dir,"test.locker")};
 const server=spawn(path.join(dir,"BackendServer.exe"),[],{cwd:dir,stdio:["ignore","pipe","pipe"],
  env:{...env,NODE_OPTIONS:'--require "'+path.join(__dirname,"local-only.cjs").replace(/\\/g,"/")+'"'}});
 let log="",closed=false; server.stdout.on("data",b=>log+=b); server.stderr.on("data",b=>log+=b);
 const gone=new Promise(r=>server.on("exit",()=>{closed=true;r()}));
 try{
  for(let i=0;!(log.includes("login service listening") && log.includes("social service"));i++){
   if(closed || i>150) throw Error("The server did not start:\n"+log.slice(-3000)); await delay(100);
  }
  if(log.includes("already in use") || log.includes("unavailable")) throw Error("Close LiveNite first. Its ports are in use.");
  await work({cwd:dir,env});
 } catch(e) {
  console.log(log.split("\n").filter(s=>s.startsWith("LiveNite")).slice(-20).join("\n")+"\nFiles: "+fs.readdirSync(dir).join(" ")); throw e;
 } finally { server.kill(); await gone; await delay(200); fs.rmSync(dir,{recursive:true,force:true,maxRetries:5}); }
}
(async()=>{
 await test("locker.cjs");
 // These builds keep equipped items in different places. server.cjs signs in first, as the game does.
 for(const build of ["45","1040"]) await withServer(build,async o=>{await test("server.cjs",o);await test("lobby.cjs",o)});
 console.log("All login server checks passed.");
})().catch(e=>{console.error(e);process.exit(1)});