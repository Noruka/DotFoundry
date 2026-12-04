// Zona horaria del navegador (13/11/2026): la raíz de la aplicación (Routes.razor) la pide al abrir el circuito para cortar
// los días y los meses de los gráficos e indicadores por periodo (UserTimeZone). Sin Intl, null: se usa la del entorno.
window.dotfoundryTimeZone = function () {
    try { return Intl.DateTimeFormat().resolvedOptions().timeZone || null; }
    catch { return null; }
};
