// [테스트 전용] v18 남극 맵 (game-spec 31장): 맵·바닥 높이 해시, 거점 15곳, 연구기지 본관 벽·문, 1320m 월드(섹터 22x22) 비행기·낙하·자기장
// 사용: node v18_test.js 127.0.0.1 10521   (test/v18 설정: 기본 빌드 = 남극 맵, 본관 복도 (640,683)에 스폰)
'use strict';
process.env.BLOCKOV_REGIONS = '15';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const host = process.argv[2] || '127.0.0.1', port = +(process.argv[3] || 10521);
const vec = require('./height_vectors.json');
const start = require('fs').readFileSync(require('path').join(__dirname, '..', 'WarMapData.h'), 'latin1').match(/\{ "\w+", [\d.]+f, [\d.]+f, (\d), /g).map(s => +s.match(/(\d), $/)[1]);
const SPEED = 6;
// 걷기: 100ms마다 0.6m. 보정이 오면 false
async function walk(b, tx, tz) {
  b.drop(T.SC_CORRECT);
  for (let i = 0; i < 400; i++) {
    const dx = tx - b.x, dz = tz - b.z, d = Math.hypot(dx, dz);
    if (d < 0.05) break;
    const s = Math.min(0.58, d);
    b.move(b.x + dx / d * s, b.z + dz / d * s, dx / d * SPEED, dz / d * SPEED);
    await sleep(100);
    if (b.last(T.SC_CORRECT, m => m.at > Date.now() - 100)) return false;
  }
  await sleep(150);
  return !b.msgs.some(m => m.type === T.SC_CORRECT);
}

(async () => {
  // 1) 진영전 입장: 해시·거점
  const a = new Bot('A', host, port); await a.connect();
  const ea = await a.enter('AntA', 0);
  check(ea && ea.result === 0, `입장 (${ea && ea.x.toFixed(1)}, ${ea && ea.z.toFixed(1)})`);
  check(ea.floorHash === vec.floorHash, `바닥 높이 해시 = height_vectors.json (0x${(ea.floorHash >>> 0).toString(16)})`);
  check(Math.hypot(ea.x - 640, ea.z - 683) < 2, '연구기지 본관 복도에 스폰');
  const tr = await a.wait(T.SC_TERRITORY, () => true, 1000);
  check(tr && tr.owner.length === 15 && tr.owner.join('') === start.join(''), `거점 15곳 시작 소유 (${tr && tr.owner.join('')})`);

  // 2) 본관 벽은 막고 문은 지난다
  await walk(a, 652, 684);
  check(!(await walk(a, 652, 693)), '복도 윗벽 (z 688~690) → 보정');
  await sleep(300);
  check(await walk(a, 652, 684) && await walk(a, 640, 684) && await walk(a, 640, 695), '방 문 (x 635~644)으로 들어감');
  check(await walk(a, 640, 684) && await walk(a, 710, 683), `동쪽 바깥문으로 나감 (x ${a.x.toFixed(1)})`);
  a.close();

  // 3) 생존전: 1320m 월드
  const p = [];
  for (let i = 0; i < 2; i++) { const b = new Bot('P' + i, host, port); await b.connect(); const e = await b.enter('AntP' + i, 0, 0, '', '', 1); check(e && e.result === 0 && e.mode === 1, `생존전 입장 ${i}`); p.push(b); }
  const bs = await p[0].wait(T.SC_BR_START, () => true, 5000);
  const edge = v => Math.abs(v - 1) < 1.5 || Math.abs(v - 1319) < 1.5;
  check(bs && (edge(bs.ax) || edge(bs.az)) && (edge(bs.bx) || edge(bs.bz)), `비행 경로가 1320m 맵 경계 → 경계 (${[bs.ax, bs.az, bs.bx, bs.bz].map(v => v.toFixed(0))})`);
  const z0 = await p[0].wait(T.SC_ZONE, m => m.cr > 0, 2000);
  check(z0 && Math.abs(z0.cr - (Math.hypot(1320, 1320) / 2 + 5)) < 1, `시작 자기장 반지름 ${z0 && z0.cr.toFixed(0)}`);
  while (p[0].serverNow() < bs.start + 1500) await sleep(20);
  p[0].send(new W(T.CS_BR_DROP));
  for (const b of p) {
    const ld = await b.wait(T.SC_BR_LAND, m => m.id === b.id, 9000);
    check(ld && ld.x > 40 && ld.x < 1280 && ld.z > 40 && ld.z < 1280, `${b.label} 땅에 착지 (${ld && ld.x.toFixed(0)}, ${ld && ld.z.toFixed(0)})`);
  }
  const z1 = await p[0].wait(T.SC_ZONE, m => m.stage === 0, 8000);
  check(z1 && z1.nr === 480 && Math.hypot(z1.nx - 660, z1.nz - 660) < 938 - 480 + 1, `자기장 1단계 반지름 480 (${z1 && z1.nx.toFixed(0)}, ${z1 && z1.nz.toFixed(0)})`);
  const rs = [];
  for (const b of p) { const r = await b.wait(T.SC_BR_RESULT, () => true, 20000); rs.push(r ? r.rank : 0); }
  check(rs.slice().sort().join() === '1,2', `판이 끝남 (순위 ${rs})`);
  for (const b of p) b.close();
  console.log(failures() ? `FAILURES: ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
