// [테스트 전용] v8 더미 식별·진영 한도 (game-spec 18.10) — test/fill 설정(토큰 tok123, 사람 2·전체 3)
// 사용: node fill_test.js [host] [port]
'use strict';
const { T, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10507);

const enter = async (name, team, token = '', mode = 0) => { const b = new Bot(name, HOST, PORT); await b.connect(); const e = await b.enter(name, team, mode, '', token); b.res = e ? e.result : -1; return b; };

(async () => {
  console.log('== 더미 토큰');
  const bad = await enter('Bad', 0, 'wrong');
  check(bad.res === 7, `틀린 토큰 → BAD_TOKEN(7) → ${bad.res}`);

  console.log('== 진영 한도 (사람 2, 전체 3)');
  const h1 = await enter('H1', 0), h2 = await enter('H2', 0), h3 = await enter('H3', 0);
  check(h1.res === 0 && h2.res === 0 && h3.res === 4, `L 사람 3번째 → TEAM_LOCKED(4) → ${h3.res}`);
  const d1 = await enter('D1', 0, 'tok123', 1);
  check(d1.res === 0, '더미는 사람 한도와 별개 (L 전체 3)');
  const d2 = await enter('D2', 0, 'tok123');
  check(d2.res === 4, `L 전체 3 → 더미도 TEAM_LOCKED → ${d2.res}`);
  const r1 = await enter('R1', 1);
  check(r1.res === 0, 'R은 비어 있음');
  const tc = await h1.wait(T.SC_TEAM_COUNT, m => m.l === 3 && m.r === 1, 3000);
  check(tc !== null, 'SC_TEAM_COUNT L 3 / R 1 (더미 포함)');
  await sleep(300);
  check(d1.all.some(m => m.type === T.SC_PARTY_INFO && m.members.length === 1), "v9: 더미는 더미끼리 파티를 만들 수 있음 (PartyMode 1)");
  const cr = d1.all.find(m => m.type === T.SC_CREATE);
  check(!cr || cr.list.every(x => (x.flags & ~3) === 0), '다른 플레이어에게 더미 여부는 보내지 않음 (Flags는 스폰·진영 비트만)');

  console.log('== 자리가 나면 다시 입장');
  h2.close();
  await sleep(500);
  const h4 = await enter('H4', 0);
  check(h4.res === 0, '사람이 나가면 L 사람 자리 생김');
  for (const b of [h1, h4, d1, r1]) b.close();

  console.log(failures() ? `\n${failures()} FAILED` : '\nALL PASSED');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
