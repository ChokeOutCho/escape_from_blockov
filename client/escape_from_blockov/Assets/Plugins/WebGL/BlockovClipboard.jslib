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
