// Browser time zone: the app root (Routes.razor) requests it when the circuit opens, to split the days and months of
// period charts and KPIs (UserTimeZone). Without Intl it returns null and the environment's time zone is used.
window.dotfoundryTimeZone = function () {
    try { return Intl.DateTimeFormat().resolvedOptions().timeZone || null; }
    catch { return null; }
};
