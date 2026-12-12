// [테스트 전용] v10 탄창·재장전·진열대·무기 이동속도 (game-spec 20장) — test/v10 설정 (걷기 9, 무기표 = 실제 weapons.txt)
// 사용: node v10_test.js [host] [port]
'use strict';
const { T, W, Bot, check, sleep, failures } = require('./v8lib');
const HOST = process.argv[2] || '127.0.0.1';
const PORT = +(process.argv[3] || 10512);
const SC_AMMO = 3143, SC_WEAPON_DEFS = 3101, SC_INVENTORY = 3115;
const bot = async (label, name, team) => { const b = new Bot(label, HOST, PORT); await b.connect(); b.me = await b.enter(name, team); return b; };

(async () => {
  const a = await bot('A', 'Alpha', 0), b = await bot('B', 'Bravo', 1);
  await sleep(300);

  console.log('== SC_WEAPON_DEFS v10 (42B 항목)');
  const wd = a.all.find(m => m.type === SC_WEAPON_DEFS);
  check(wd && wd.len === 3 + 42 * 5, `무기 5종, 항목 42B (len ${wd && wd.len})`);

  console.log('== 탄창: 권총 5발 → 6번째는 거부 + SC_AMMO');
  b.drop(T.SC_FIRE); a.drop(SC_AMMO);
  for (let i = 0; i < 5; i++) { a.fire(a.x + 10, a.z); await sleep(420); }
  await sleep(200);
  const fired = b.msgs.filter(m => m.type === T.SC_FIRE && m.shooter === a.id).length;
  check(fired === 5, `5발 모두 발사 (${fired})`);
  b.drop(T.SC_FIRE);
  a.fire(a.x + 10, a.z);
  const am = await a.wait(SC_AMMO, () => true, 1000);
  check(am !== null, '탄 없음 → SC_AMMO 보정');
  check((await b.wait(T.SC_FIRE, m => m.shooter === a.id, 500)) === null, '탄 없음 → 발사 안 됨 (위반 아님)');
  check((await a.wait(T.SC_KICK, () => true, 200)) === null, '킥 없음');

  console.log('== 재장전 2초');
  a.send(new W(3027).u8(1));
  await sleep(1000);
  a.fire(a.x + 10, a.z);
  check((await b.wait(T.SC_FIRE, m => m.shooter === a.id, 500)) === null, '재장전 중 발사 거부');
  await sleep(1200);
  a.fire(a.x + 10, a.z);
  check((await b.wait(T.SC_FIRE, m => m.shooter === a.id, 800)) !== null, '재장전 끝 → 발사');

  console.log('== 본진 진열대: 본진 밖에서는 거부');
  a.drop(SC_INVENTORY);
  a.send(new W(3029).u8(4));
  const inv = await a.wait(SC_INVENTORY, () => true, 800);
  check(inv && inv.capacity >= 1 && inv.equip.length === 5, '본진 밖 → 인벤토리 그대로 (재동기화, v16 형식)');

  console.log('== 무기 이동속도: 권총 +10% (9.9 m/s 허용, 12 m/s 보정)');
  a.drop(T.SC_CORRECT);
  for (let i = 0; i < 5; i++) { a.move(a.x + 0.99, a.z, 9.9, 0); await sleep(100); }
  check((await a.wait(T.SC_CORRECT, () => true, 300)) === null, '9.9 m/s → 보정 없음');
  a.move(a.x + 1.2, a.z, 12, 0);
  check((await a.wait(T.SC_CORRECT, () => true, 500)) !== null, '12 m/s → 위치 보정');

  a.close(); b.close();
  console.log(failures() ? `${failures()} FAILED` : 'ALL PASSED');
  process.exit(failures() ? 1 : 0);
})();
