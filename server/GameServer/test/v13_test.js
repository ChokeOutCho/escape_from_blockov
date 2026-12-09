// [테스트 전용] v13 높이 필드 · 점프 (game-spec 24장) — test/v13 설정으로 띄운 서버
//  스폰 = 섹터 (5,9) 중심 (220, 380). 근처 모래주머니 (229, 375) 6x4 → x 226~232, z 373~377, 윗면 1.0m
//  점프: jump_velocity 9.5, gravity 30 → 최고 1.5m, 체공 0.63초
// 사용: node v13_test.js [host] [port]
'use strict';
const fs = require('fs');
const path = require('path');
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10514);

function fnv(buf) { let h = 2166136261 >>> 0; for (const b of buf) { h ^= b; h = Math.imul(h, 16777619) >>> 0; } return h >>> 0; }

(async () => {
  const a = new Bot('A', HOST, PORT), b = new Bot('B', HOST, PORT);
  await a.connect(); const ea = await a.enter('Alpha', 0);
  await b.connect(); const eb = await b.enter('Bravo', 1);
  check(ea && ea.result === 0 && eb && eb.result === 0, '입장');

  const floorFile = path.join(__dirname, '../../../map/v11/out/floor.raw');
  if (fs.existsSync(floorFile)) {
    const want = fnv(fs.readFileSync(floorFile));
    check(ea.floorHash === want, `SC_ENTER_GAME FloorHash 0x${(ea.floorHash >>> 0).toString(16)} == floor.raw 0x${want.toString(16)}`);
  }
  await sleep(400);

  let seq = 0;
  const nCorr = () => a.all.filter(m => m.type === T.SC_CORRECT).length;
  // 클라 송신 시각을 직접 정해 보내는 이동 (t = 서버 시각 추정)
  const mv = (x, z, t) => { a.x = x; a.z = z; a.send(new W(T.CS_MOVE).f(x).f(z).f(0).f(0).f(0).u16(++seq).u32(t >>> 0)); };
  const jump = (t) => a.send(new W(T.CS_JUMP).f(a.x).f(a.z).u32(t >>> 0));
  const lastY = () => { const m = b.last(T.SC_MOVE, x => x.id === ea.id); return m ? m.y : null; };
  // 이동 한 번에 1m 이하, 100ms 간격 (10 m/s)
  const walkTo = async (x, z) => {
    for (;;) {
      const dx = x - a.x, dz = z - a.z, d = Math.hypot(dx, dz);
      if (d < 0.01) break;
      const s = Math.min(1, d);
      mv(a.x + dx / d * s, a.z + dz / d * s, a.serverNow());
      await sleep(100);
    }
  };

  console.log('== 모래주머니 앞까지 걷기');
  await walkTo(224, 375);
  await sleep(200);
  check(nCorr() === 0, '걷는 동안 보정 없음');

  console.log('== 점프 없이 모래주머니로: 막힘');
  mv(225, 375, a.serverNow()); await sleep(100);
  mv(226.3, 375, a.serverNow());
  const c1 = await a.wait(T.SC_CORRECT, () => true, 800);
  check(c1 !== null, '점프 없이 1.0m 칸으로 → 보정');
  if (c1) { a.x = c1.x; a.z = c1.z; }
  await sleep(300);
  await walkTo(224, 375);
  await sleep(300);

  console.log('== 점프해서 올라서기');
  a.drop(T.SC_CORRECT); b.drop(T.SC_JUMP); b.drop(T.SC_MOVE);
  let n0 = nCorr();
  const t0 = a.serverNow() - 40;      // 시계 추정 오차로 미래가 되면 서버가 쓰레기 값으로 본다 → 조금 과거로
  jump(t0);
  const jb = await b.wait(T.SC_JUMP, m => m.id === ea.id, 800);
  check(jb && jb.t === (t0 >>> 0) && jb.y === 0, `B가 SC_JUMP 수신 (시작 시각 = 보낸 시각, 높이 0)`);
  // 100ms마다: 225, 226.5, 228, 229, 229.5, 229.5 (0.17초에 x=226 칸 진입, 높이 약 1.2)
  const path1 = [225, 226.5, 228, 229, 229.5, 229.5, 229.5];
  for (let k = 0; k < path1.length; k++) { mv(path1[k], 375, t0 + 100 * (k + 1)); await sleep(100); }
  await sleep(200);
  check(nCorr() === n0, '점프 경로 보정 없음');
  check(lastY() === 1.0, `모래주머니 위에 착지: SC_MOVE.Y = ${lastY()} (기대 1.0)`);

  console.log('== 위에서 걷기');
  await walkTo(231, 375);
  await sleep(200);
  check(nCorr() === n0 && lastY() === 1.0, `윗면 걷기: 보정 없음, Y = ${lastY()}`);

  console.log('== 제자리 점프 (이동 없이) → 다시 윗면에 착지');
  b.drop(T.SC_JUMP);
  jump(a.serverNow());
  const jb2 = await b.wait(T.SC_JUMP, m => m.id === ea.id, 800);
  check(jb2 && jb2.y === 1.0, `윗면에서 점프 시작 높이 ${jb2 && jb2.y}`);
  await sleep(900);
  mv(231, 375, a.serverNow());
  await sleep(200);
  check(lastY() === 1.0, `정지 중 서버가 수직 진행 → 윗면 착지 Y = ${lastY()}`);

  console.log('== 공중 점프 거부');
  a.drop(T.SC_CORRECT);
  const t1 = a.serverNow();
  jump(t1);
  await sleep(150);
  jump(t1 + 150);
  const c2 = await a.wait(T.SC_CORRECT, () => true, 800);
  check(c2 !== null, '공중(0.15초, 약 1.1m 위)에서 다시 점프 → 보정');
  await sleep(900);

  console.log('== 걸어서 떨어지기');
  a.drop(T.SC_CORRECT);
  n0 = nCorr();
  await walkTo(235, 375);
  await sleep(300);
  mv(235, 375, a.serverNow());
  await sleep(200);
  check(nCorr() === n0, '떨어지는 동안 보정 없음');
  check(lastY() === 0, `땅에 내려옴 Y = ${lastY()}`);

  console.log('== 구르기로는 못 올라감 (땅 높이로 굴러 모래주머니 앞에서 멈춤)');
  b.drop(T.SC_ROLL);
  a.send(new W(T.CS_ROLL).f(a.x).f(a.z).f(-1).f(0).u32(a.serverNow() >>> 0));
  const roll = await b.wait(T.SC_ROLL, m => m.id === ea.id, 800);
  check(roll && roll.ex >= 232.4, `구르기 도착 x = ${roll && roll.ex.toFixed(2)} (모래주머니 오른쪽 끝 232 앞)`);

  a.close(); b.close();
  console.log(failures() ? `FAIL ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})();
