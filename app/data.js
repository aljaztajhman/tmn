// Made-up programs. cpu, disk, gpu, net are % of what the PC can do; mem is GB of 16.
const PAINT={ochre:['#f7b917','#17181a'],marine:['#1d5c9e','#fff'],oxide:['#b5341f','#fff'],bottle:['#1f6b45','#fff'],plum:['#7a2e5d','#fff'],brown:['#6e4a2f','#fff'],sky:['#8fc1ec','#17181a'],steel:['#5a6066','#fff']};
const PROG={
 reel:{n:'Reel Export',p:'ochre',c:'#ff9c86',v:[71,2.4,9,18,0],win:0,k:8,what:'Renders video. It has no window open.',lose:'Ending it stops the export it is working on.',parts:['Render, six at once','Preview','Sound']},
 kestrel:{n:'Kestrel',p:'marine',c:'#9fc6ff',v:[12,3.9,3,4,4],win:1,k:47,what:'Your browser, with 14 pages open.',lose:'Its pages come back when you open it again.',parts:['Page: Mail','Page: Video, playing sound','Page: Spreadsheet','11 more pages','4 add-ons','Graphics']},
 lumen:{n:'Lumen Photo',p:'oxide',c:'#ffd36b',v:[2,2.1,1,3,0],win:1,k:3,unsaved:1,what:'Photo editor with “Bled, winter” open.',lose:'It has changes you haven’t saved.',parts:['Editor','Thumbnails','Colour profiles']},
 pal:{n:'Palaver',p:'plum',c:'#d9b0ee',v:[2,1.1,0,1,1],win:1,k:7,what:'Chat. It starts by itself when you sign in.',lose:'You get no messages until you open it again.',parts:['Window','Calls','Notifications','4 helpers']},
 sync:{n:'Foldersync',p:'bottle',c:'#b7e08a',v:[6,.5,22,0,31],win:0,k:2,what:'Copies your folders to the cloud. It is uploading 1,240 files.',lose:'The upload carries on next time.',parts:['Upload','Watching folders']},
 arcadia:{n:'Arcadia',p:'brown',c:'#e8c7a0',v:[1,.7,1,0,12],win:0,k:5,what:'Game store, downloading an update in the background.',lose:'The download carries on next time.',parts:['Store','Downloads','3 helpers']},
 drift:{n:'Drift Music',p:'sky',c:'#9be3d3',v:[1,.5,0,0,1],win:1,k:4,what:'Music player. It is playing.',lose:'The music stops.',parts:['Player','Library','2 helpers']},
 windows:{n:'Windows itself',p:'steel',c:'#d6d6d3',v:[2,1.6,3,2,0],lock:1,k:92,what:'What Windows needs to run. TMN won’t let you end these.',parts:['Desktop and taskbar','Security','Drivers','Kept in reserve']},
};
const SMALL=['Clipboard helper','Printer status','Touchpad','Sound panel','Camera tray','Note pins','Update checker','Font agent','Keyboard lights','Bluetooth','Screen colour','Weather','Backup agent','PDF helper'].map((n,i)=>({n,v:[+(.04+i%4*.05).toFixed(1),+(.02+i%5*.02).toFixed(2),0,0,0]}));
const SMALLSUM=[1,.7,1,0,0];
const RES=[{n:'Processor',u:'%',max:100,the:'the processor'},{n:'Memory',u:'GB',max:16,the:'memory'},{n:'Disk',u:'%',max:100,the:'the disk'},{n:'Graphics',u:'%',max:100,the:'the graphics card'},{n:'Network',u:'%',max:100,the:'the connection'}];
const fmt=(r,v)=>r==1?(v>=1?v.toFixed(1)+' GB':Math.round(v*1024/10)*10+' MB'):r==4?(v*.11>=1?(v*.11).toFixed(1)+' MB/s':v?Math.round(v*110)+' KB/s':'0'):(v>=10?Math.round(v):+v.toFixed(1))+'%';
const CAP='<span class="cap" aria-hidden="true"><i><svg viewBox="0 0 10 10"><path d="M0 5h10"/></svg></i><i><svg viewBox="0 0 10 10"><path d="M.5.5h9v9h-9z"/></svg></i><i><svg viewBox="0 0 10 10"><path d="M0 0l10 10M10 0L0 10"/></svg></i></span>';
const still=()=>matchMedia('(prefers-reduced-motion: reduce)').matches;
const rnd=s=>{const x=Math.sin(s*127.1)*43758.5453;return x-Math.floor(x)};
