// Action shortcuts (Services/ActionShortcuts): a field sends its value when the focus leaves it. A click on a button takes
// the focus away; a key does not, so the action would run without what is still being typed.
window.dotfoundryLeaveField = function () {
    const field = document.activeElement;
    if (field && (field.matches('input, textarea, select') || field.isContentEditable)) field.blur();
};
