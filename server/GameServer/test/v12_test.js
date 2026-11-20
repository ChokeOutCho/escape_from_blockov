// [테스트 전용] v12 송신 시각 (game-spec 23장) — test/v11 설정으로 띄운 서버 (두 봇이 같은 섹터에 스폰)
//  CS_MOVE / CS_ROLL의 SendTimeMs를 서버가 검증해 SC_MOVE.TimeMs / SC_ROLL.StartTimeMs로 중계하는지 확인
//  규칙: [now-300, now] 안이면 그대로, 300~2000ms 과거면 now-300, 미래·2000ms 넘게 과거(쓰레기)면 now, 직전 이력 시각 이하면 직전+1
// 사용: node v12_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10513);
const TOL = 40;     // 로컬 시계 추정 오차 + 서버 틱(33ms)

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장');
  await sleep(500);

  // 제자리 이동(이동량 0)으로 시각 규칙만 본다
  let seq = 0;
  const moveAt = async (t) => {
    b.drop(T.SC_MOVE);
    const sent = a.serverNow();
    a.send(new W(T.CS_MOVE).f(a.x).f(a.z).f(0).f(0).f(0).u16(++seq).u32(t >>> 0));
    const m = await b.wait(T.SC_MOVE, x => x.id === ea.id, 1000);
    return { m, sent };
  };
  const near = (v, want) => v !== null && Math.abs(((v - want) | 0)) <= TOL;

  console.log('== CS_MOVE 송신 시각 검증');
  let r = await moveAt(a.serverNow() - 1000);
  // now-300으로 자른 뒤 직전 이력(정지 보충 200ms 간격)+1과 비교해 늦은 쪽 → [now-300, now] 범위
  check(r.m && ((r.m.t - (r.sent - 300 - TOL)) | 0) >= 0 && ((r.m.t - r.sent) | 0) <= TOL, `1000ms 과거 → now-300 이후로 자름 (${r.m && ((r.m.t - r.sent) | 0)})`);

  let now = a.serverNow();
  r = await moveAt(now - 80);
  check(r.m && r.m.t === ((now - 80) >>> 0), `80ms 과거 → 그대로 (${r.m && ((r.m.t - now) | 0)})`);
  const last = r.m ? r.m.t : 0;

  r = await moveAt(a.serverNow() - 250);
  check(r.m && r.m.t === ((last + 1) >>> 0), `직전 이력보다 이전 → 직전+1 (${r.m && ((r.m.t - last) | 0)})`);

  await sleep(100);
  r = await moveAt(0);
  check(r.m && near(r.m.t, r.sent), `쓰레기 값(0) → 서버 수신 시각 (${r.m && ((r.m.t - r.sent) | 0)})`);

  await sleep(100);
  r = await moveAt(a.serverNow() + 500);
  check(r.m && near(r.m.t, r.sent), `미래 500ms → 서버 수신 시각 (${r.m && ((r.m.t - r.sent) | 0)})`);

  console.log('== CS_ROLL 송신 시각');
  await sleep(400);
  b.drop(T.SC_ROLL);
  now = a.serverNow();
  a.send(new W(T.CS_ROLL).f(a.x).f(a.z).f(1).f(0).u32((now - 60) >>> 0));
  const roll = await b.wait(T.SC_ROLL, x => x.id === ea.id, 1000);
  check(roll && roll.t === ((now - 60) >>> 0), `SC_ROLL StartTimeMs = 보낸 시각 (${roll && ((roll.t - now) | 0)})`);

  // 구르기 끝(+250) 이후 이동: 이력 순서상 구르기 도착 시각보다 뒤
  await sleep(450);
  if (roll) { a.x = roll.ex; a.z = roll.ez; }
  r = await moveAt(a.serverNow() - 20);
  check(r.m && roll && ((r.m.t - (roll.t + 250)) | 0) > 0, `구르기 뒤 이동 시각 > 구르기 도착 시각 (${r.m && roll && ((r.m.t - roll.t) | 0)})`);
  check(!a.msgs.some(m => m.type === T.SC_CORRECT || m.type === T.SC_KICK), '보정·킥 없음');

  a.close(); b.close();
  const f = failures();
  console.log(f ? `\n${f} FAILED` : '\nALL PASSED');
  process.exit(f ? 1 : 0);
})();
