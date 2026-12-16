// 클립보드 복사 (파티 코드, game-spec 18.9). http(비보안) 페이지에서는 navigator.clipboard가 없을 수 있어 execCommand로 대신한다.
var BlockovClipboardLib = {
  BlockovClipboard_Copy: function (textPtr) {
    var text = UTF8ToString(textPtr);
    function fallback() {
      try {
        var ta = document.createElement('textarea');
        ta.value = text;
        ta.style.cssText = 'position:fixed;left:-1000px;top:-1000px;';
        document.body.appendChild(ta);
        ta.select();
        document.execCommand('copy');
        ta.remove();
      } catch (e) { }
    }
    if (navigator.clipboard && window.isSecureContext) navigator.clipboard.writeText(text).catch(fallback);
    else fallback();
  }
};
mergeInto(LibraryManager.library, BlockovClipboardLib);

// 마우스 잠금 (game-spec 24.1a, 2026-12-17): Unity Web은 stickyCursorLock(기본 켜짐) 때문에 브라우저가 잠금을 풀어도
// Cursor.lockState가 Locked로 남고, 다시 Locked로 설정해도 상태가 바뀌지 않아 재요청하지 않는다 → 숄더뷰에서 마우스가 화면 끝에 닿으면 회전이 멈춤.
// 실제 잠금은 document.pointerLockElement로 보고, 재요청은 다음 사용자 입력(마우스 떼기·키 누르기) 안에서 직접 한다.
var BlockovPointerLockLib = {
  BlockovPointer_IsLocked: function () {
    return document.pointerLockElement ? 1 : 0;
  },
  BlockovPointer_RequestOnNextInput: function () {
    var c = Module['canvas'];
    if (!c || window.__blockovLockReq) return;
    window.__blockovLockReq = true;
    var fire = function () {
      window.__blockovLockReq = false;
      document.removeEventListener('mouseup', fire, true);
      document.removeEventListener('keydown', fire, true);
      if (document.pointerLockElement) return;
      try { var p = c.requestPointerLock(); if (p && p.catch) p.catch(function () { }); } catch (e) { }
    };
    document.addEventListener('mouseup', fire, true);
    document.addEventListener('keydown', fire, true);
  }
};
mergeInto(LibraryManager.library, BlockovPointerLockLib);
