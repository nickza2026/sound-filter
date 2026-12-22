import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { runInNewContext } from 'node:vm';

const code = readFileSync(new URL('../extension/action.js',import.meta.url),'utf8');
function worker() {
  const calls = [];
  let click, open = null;
  const chrome = {
    action:{onClicked:{addListener(fn){ click=fn; }}},
    runtime:{ getURL:name=>'chrome-extension://test/'+name, sendMessage:async()=>open },
    tabs:{
      async create(params){ calls.push(params);return {id:42,status:'complete'}; },
      async update(id,params){ calls.push({id,...params}); }
    },
    windows:{async update(){}}
  };
  runInNewContext(code,{chrome});
  return {calls, click, panel(info){open={windowId:1,id:42,...info};}};
}
test('rapid clicks open a single control tab and active capture is never redirected',async()=>{
  const w=worker();
  const tab={url:'https://www.youtube.com/watch?v=test',id:123};
  await Promise.all([w.click(tab),w.click(tab)]);
  assert.equal(w.calls.length,1);
  assert.equal(w.calls[0].url,'chrome-extension://test/panel.html?source=123');
  w.panel({active:true,sourceId:123});
  await w.click({...tab,id:456});
  assert.equal(w.calls[1].url,undefined);
  w.panel({active:false,sourceId:123});
  await w.click({...tab,id:456});
  assert.equal(w.calls[2].url,'chrome-extension://test/panel.html?source=456');
});
test('only YouTube gets a capture target',async()=>{
  for (const url of ['https://www.youtube.com.example.org/', 'https://example.org/',undefined]) {
    const w=worker();
    await w.click({url,id:123});
    assert.equal(w.calls[0].url,'chrome-extension://test/panel.html');
  }
  const w=worker();
  await w.click({url:'https://music.youtube.com/',id:456});
  assert.equal(w.calls[0].url,'chrome-extension://test/panel.html?source=456');
});
