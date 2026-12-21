(function () {
  "use strict";
  var script = document.querySelector("script[data-request]");
  if (!script) return;
  var id = script.getAttribute("data-request") || "";
  var secret = script.getAttribute("data-secret") || "";
  var title = document.getElementById("pairTitle");
  var lead = document.getElementById("pairLead");
  var status = document.getElementById("pairStatus");
  var stopped = false;

  function stop(titleText, leadText, statusText) {
    stopped = true;
    if (title) title.textContent = titleText;
    if (lead) lead.textContent = leadText;
    if (status) status.textContent = statusText;
  }

  function poll() {
    if (stopped) return;
    fetch("/api/pair/status?id=" + encodeURIComponent(id) + "&secret=" + encodeURIComponent(secret), {
      cache: "no-store",
      credentials: "omit"
    }).then(function (response) {
      if (!response.ok) throw new Error("status");
      return response.json();
    }).then(function (data) {
      if (data.status === "approved") {
        stopped = true;
        if (title) title.textContent = "Подключено";
        if (lead) lead.textContent = "Компьютер подтвердил устройство. Открываю EasyLocalDrop…";
        if (status) status.textContent = "Перенаправляю…";
        location.replace("/pair/claim?id=" + encodeURIComponent(id) + "&secret=" + encodeURIComponent(secret));
      } else if (data.status === "rejected") {
        stop("Подключение отклонено", "На компьютере отклонили этот запрос. Нажми «Новый код» в EasyLocalDrop и отсканируй QR ещё раз.", "Подключение не выполнено");
      } else if (data.status === "expired") {
        stop("Код устарел", "QR-код действовал 3 минуты. Нажми «Новый код» в EasyLocalDrop и отсканируй новый QR.", "Время ожидания вышло");
      } else {
        if (status) status.textContent = "Жду подтверждения на компьютере…";
        window.setTimeout(poll, 1200);
      }
    }).catch(function () {
      if (status) status.textContent = "Нет связи с компьютером. Пробую ещё раз…";
      window.setTimeout(poll, 2000);
    });
  }

  window.setTimeout(poll, 800);
})();
