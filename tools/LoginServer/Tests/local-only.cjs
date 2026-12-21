// Loaded into the server under test, so it never opens a port to the network or a firewall question.
const net=require("net"),listen=net.Server.prototype.listen;
net.Server.prototype.listen=function(port,...rest){
 if(port && typeof port==="object") return listen.call(this,{...port,host:"127.0.0.1"},...rest);
 return listen.call(this,{port,host:"127.0.0.1"},...rest.filter(a=>typeof a==="function"));
};