// [테스트 전용] 로비 [봇 추가] → 더미 프로세스가 봇 접속 → 파티장 따라가기 (game-spec 19.12, 19.13)
// 사용: 서버(game_config.txt) + DummyClient(fill 모드) 실행 중에 node lobby_bot_test.js [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('../../GameServer/test/v8lib');
const PORT = +(process.argv[2] || 10301);
(async () => {
  const a = new Bot('A', '127.0.0.1', PORT); await a.connect();
  a.lobbyCreate('Leader');
  const ia = await a.wait(T.SC_LOBBY_INFO, () => true, 2000);
  a.send(new W(T.CS_LOBBY_BOT).u8(1).u8(1)); a.send(new W(T.CS_LOBBY_BOT).u8(2).u8(1));
  await a.wait(T.SC_LOBBY_INFO, m => m.slots.filter(s => s.kind === 2).length === 2, 2000);
  a.send(new W(T.CS_LOBBY_START).u8(1));
  const e = await a.wait(T.SC_ENTER_GAME, () => true, 3000);
  check(e && e.result === 0, 'leader entered ' + (e && e.result));
  await a.adopt(e);
  const pi = await a.wait(T.SC_PARTY_INFO, m => m.members.length === 3, 8000);
  check(pi !== null, 'two bots joined party');
  let near = 0, samples = 0;
  for (let i = 0; i < 60; i++) {
    a.drop(T.SC_PARTY_POS);
    const p = await a.wait(T.SC_PARTY_POS, () => true, 2000);
    if (!p) continue;
    samples++;
    const ds = p.list.filter(x => x.id !== a.id).map(x => Math.hypot(x.x - a.x, x.z - a.z));
    console.log('  dist', ds.map(d => d.toFixed(1)).join(' '), 'states', p.list.map(x => x.state).join(''));
    if (i >= 40 && ds.every(d => d < 16)) near++;
    await sleep(700);
  }
  check(near >= 3, 'bots follow within 15m (late samples ' + near + ')');
  a.close();
  console.log(failures() ? 'FAILED' : 'ALL PASSED');
  process.exit(failures() ? 1 : 0);
})();
