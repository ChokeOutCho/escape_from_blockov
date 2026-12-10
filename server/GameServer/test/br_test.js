// [테스트 전용] v14 생존전 뼈대 (game-spec 26장): 모드 입장·더미 허브 채우기·대기실 피해 없음·비행기·낙하·착지·자기장·순위·대기실 복귀
// 사용: node br_test.js 127.0.0.1 10515   (test/br 설정: 진영전 방 0, 생존전 방 1, 정원 4)
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const host = process.argv[2] || '127.0.0.1', port = +(process.argv[3] || 10515);
const TOKEN = 'blockov-dummy';

(async () => {
  // 1) 더미 허브 등록
  const hub = new Bot('hub', host, port); await hub.connect();
  hub.send(new W(T.CS_DUMMY_HUB).ascii(TOKEN, 16));
  await sleep(150);

  // 2) 사람 A 생존전 입장
  const a = new Bot('A', host, port); await a.connect();
  const ea = await a.enter('BrA', 0, 0, '', '', 1);
  check(ea && ea.result === 0 && ea.len === 71 && ea.mode === 1, `A 생존전 입장 (71B, mode ${ea && ea.mode}, room ${ea && ea.id})`);
  const st0 = await a.wait(T.SC_BR_STATE, m => m.phase === 0 && m.endMs > 0, 1500);
  check(st0 && st0.total === 4 && st0.humans === 1, `대기실 카운트다운 시작 (정원 ${st0 && st0.total}, 사람 ${st0 && st0.humans})`);
  const z0 = await a.wait(T.SC_ZONE, () => true, 500);
  check(z0 && z0.stage === 255, '대기실 자기장 없음 (Stage 255)');
  const fr = await hub.wait(T.SC_BR_FILL_REQUEST, () => true, 1500);
  check(fr && fr.room === 1 && fr.count === 3, `허브에 빈자리 요청 (방 ${fr && fr.room}, ${fr && fr.count}명)`);

  // 3) 진영전 입장은 그대로 (방 0, mode 0)
  const w = new Bot('W', host, port); await w.connect();
  const ew = await w.enter('WarW', 0);
  check(ew && ew.result === 0 && ew.mode === 0, `진영전 입장 mode ${ew && ew.mode}`);
  w.close();

  // 4) 더미 2명 → 대기실 사격은 피해 없음
  const ds = [];
  for (let i = 0; i < 2; i++) { const d = new Bot('D' + i, host, port); await d.connect(); const e = await d.enter('BrD' + i, 0, 0, '', TOKEN, 1); check(e && e.result === 0, `더미 ${i} 생존전 입장`); ds.push(d); }
  await sleep(300);
  {
    const d = ds[0];
    const s = a.fire(d.x, d.z); await sleep(120); a.hit(s, d);
    const dm = await d.wait(T.SC_DAMAGE, () => true, 500);
    check(dm === null, '대기실: 명중 보고해도 피해 없음');
  }
  // 5) 마지막 더미 → 정원 → br_full_start_ms 안에 시작
  { const d = new Bot('D2', host, port); await d.connect(); const e = await d.enter('BrD2', 0, 0, '', TOKEN, 1); check(e && e.result === 0, '더미 2 생존전 입장 (정원)'); ds.push(d); }
  const extra = new Bot('X', host, port); await extra.connect();
  const ex = await extra.enter('BrX', 0, 0, '', TOKEN, 1);
  check(ex && ex.result !== 0, `정원 초과 더미 거절 (result ${ex && ex.result})`);
  extra.close();

  const bs = await a.wait(T.SC_BR_START, () => true, 2500);
  check(bs && bs.total === 4 && bs.speed === 400 && bs.fallMs === 800, `SC_BR_START (총 ${bs && bs.total}명, 경로 (${bs && bs.ax.toFixed(0)},${bs && bs.az.toFixed(0)})→(${bs && bs.bx.toFixed(0)},${bs && bs.bz.toFixed(0)}))`);
  const stP = await a.wait(T.SC_BR_STATE, m => m.phase === 1, 500);
  check(stP && stP.alive === 4, `비행기 단계 (생존 ${stP && stP.alive})`);
  for (const d of ds) check(!!(await d.wait(T.SC_BR_START, () => true, 500)), `${d.label} SC_BR_START`);

  // 6) 판 중 입장 거절
  const late = new Bot('L', host, port); await late.connect();
  const el = await late.enter('BrLate', 0, 0, '', '', 1);
  check(el && el.result === 8, `판 진행 중 입장 → ENTER_MATCH_RUNNING (result ${el && el.result})`);
  late.close();

  // 7) A 뛰어내리기 → SC_BR_DROP(본인) → 낙하 이동 검사 → SC_BR_LAND
  while (a.serverNow() < bs.start + 300) await sleep(20);
  a.send(new W(T.CS_BR_DROP));
  const dr = await a.wait(T.SC_BR_DROP, m => m.id === ea.id, 800);
  check(!!dr && dr.x > 0 && dr.z > 0, `A 낙하 시작 (${dr && dr.x.toFixed(1)}, ${dr && dr.z.toFixed(1)})`);
  if (dr) {
    a.x = dr.x; a.z = dr.z;
    await sleep(250);
    const nx = Math.min(950, dr.x + 2);
    a.move(nx, dr.z, 9, 0);
    check((await a.wait(T.SC_CORRECT, () => true, 200)) === null, '낙하 중 이동 2m (벽 판정 없음) 통과');
    a.move(nx + 40, dr.z, 9, 0);
    check(!!(await a.wait(T.SC_CORRECT, () => true, 400)), '낙하 중 40m 이동 → 보정');
    a.x = nx; a.z = dr.z;
    const ld = await a.wait(T.SC_BR_LAND, m => m.id === ea.id, 1500);
    check(!!ld, `A 착지 (${ld && ld.x.toFixed(1)}, ${ld && ld.z.toFixed(1)})`);
  }
  // 8) 더미는 서버가 자동으로 떨어뜨린다
  for (const d of ds) {
    const dd = await d.wait(T.SC_BR_DROP, m => m.id === d.id, 4000);
    check(!!dd, `${d.label} 자동 낙하`);
  }

  // 9) 자기장 → 순위 1~4
  const zn = await a.wait(T.SC_ZONE, m => m.stage === 0, 5000);
  check(zn && zn.nr === 0 && zn.dps === 60 && zn.shrinkEnd - zn.shrinkStart === 1500, `자기장 0단계 공지 (다음 반지름 ${zn && zn.nr}, 초당 ${zn && zn.dps})`);
  const all = [a, ...ds];
  const ranks = [];
  for (const b of all) {
    const r = await b.wait(T.SC_BR_RESULT, () => true, 9000);
    ranks.push(r ? r.rank : 0);
    if (r) console.log(`    ${b.label}: #${r.rank}/${r.total} kills ${r.kills} survive ${r.surviveMs}ms killer ${r.killer}`);
  }
  check(ranks.slice().sort().join(',') === '1,2,3,4', `순위 1~4 모두 한 번씩 (${ranks.join(',')})`);
  const anyZoneDmg = all.some(b => b.all.some(m => m.type === T.SC_DAMAGE && m.attacker === 0));
  check(anyZoneDmg, '자기장 피해 (공격자 0)');
  const stE = await a.wait(T.SC_BR_STATE, m => m.phase === 3 && m.matchId === 1, 3000);
  check(!!stE && stE.alive <= 1, `결과 단계 (생존 ${stE && stE.alive})`);
  const stL = await a.wait(T.SC_BR_STATE, m => m.phase === 0 && m.matchId === 1, 3000);
  check(!!stL, '결과 뒤 대기실로');
  const rs = await a.wait(T.SC_RESPAWN, () => true, 1000);
  check(!!rs, `A 대기실 부활 (${rs && rs.x.toFixed(1)}, ${rs && rs.z.toFixed(1)})`);
  // 대기실이 다시 열렸으니 입장 가능 (정원 4: 더미 하나를 내보내고)
  ds[2].close(); await sleep(300);
  const l2 = new Bot('L2', host, port); await l2.connect();
  const el2 = await l2.enter('BrLate2', 0, 0, '', '', 1);
  check(el2 && el2.result === 0, '대기실로 돌아온 뒤 입장 가능');
  l2.close();

  for (const b of [hub, a, ...ds]) b.close();
  console.log(failures() ? `FAILURES: ${failures()}` : 'ALL PASS');
  process.exit(failures() ? 1 : 0);
})().catch(e => { console.error(e); process.exit(2); });
