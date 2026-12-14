"use strict";
document.querySelector("[data-menu]")?.addEventListener("click", (event) => {
  const button = event.currentTarget;
  const open = button.getAttribute("aria-expanded") !== "true";
  button.setAttribute("aria-expanded", String(open));
  document.getElementById("navigation").classList.toggle("open", open);
});
document.querySelectorAll("form").forEach((form) => {
  let dirty = false;
  let checking = false;
  let connectionChecked = false;
  const buttons = form.querySelectorAll("button[type=submit]");
  function pending(text) {
    buttons.forEach((button) => {
      if (!button.dataset.original) button.dataset.original = button.textContent;
      button.disabled = true;
      button.textContent = text;
    });
  }
  function restoreButtons() {
    buttons.forEach((button) => {
      button.disabled = false;
      if (button.dataset.original) button.textContent = button.dataset.original;
    });
  }
  function submitNormally() {
    dirty = false;
    pending("正在保存…");
  }
  form.addEventListener("input", () => { dirty = true; });
  form.querySelector("[data-cancel]")?.addEventListener("click", (event) => {
    if (dirty && !window.confirm("有尚未保存的内容，确认放弃？")) event.preventDefault();
  });
  form.addEventListener("submit", async (event) => {
    if (connectionChecked) {
      connectionChecked = false;
      submitNormally();
      return;
    }
    if (checking) { event.preventDefault(); return; }
    if (form.dataset.confirm && !window.confirm(form.dataset.confirm)) {
      event.preventDefault(); return;
    }
    if (form.method.toLowerCase() !== "post") {
      submitNormally();
      return;
    }
    // Keep the existing form and selected files when the host is already down.
    // This is a reachability check, not an offline queue or a delivery receipt.
    event.preventDefault();
    checking = true;
    form.querySelector("[data-connection-error]")?.remove();
    pending("检查连接…");
    const controller = new AbortController();
    const timeout = window.setTimeout(() => controller.abort(), 4000);
    try {
      const response = await fetch(window.location.href, {
        method: "GET", credentials: "same-origin", cache: "no-store", signal: controller.signal,
      });
      if (!response.ok || new URL(response.url).origin !== window.location.origin) throw new Error("Service unavailable");
      await response.text();
    } catch {
      const error = document.createElement("div");
      error.className = "alert alert-warning";
      error.dataset.connectionError = "true";
      error.setAttribute("role", "alert");
      error.textContent = "暂时无法连接工单服务，本次操作尚未发送。请保留本页与截图，联系主机恢复服务后再次点击提交。系统不会自动补发。";
      form.prepend(error);
      error.scrollIntoView({ block: "nearest" });
      checking = false;
      restoreButtons();
      return;
    } finally {
      window.clearTimeout(timeout);
    }
    checking = false;
    restoreButtons();
    connectionChecked = true;
    try {
      if (event.submitter) form.requestSubmit(event.submitter);
      else form.requestSubmit();
    } finally {
      connectionChecked = false;
    }
  });
  if (form.hasAttribute("data-dirty-form")) window.addEventListener("beforeunload", (event) => {
    if (dirty) { event.preventDefault(); event.returnValue = ""; }
  });
});
document.querySelectorAll("[data-images]").forEach((input) => {
  const previews = input.closest(".field-group").querySelector("[data-previews]");
  let urls = [];
  function render() {
    urls.forEach((url) => URL.revokeObjectURL(url)); urls = [];
    previews.replaceChildren();
    Array.from(input.files).forEach((file, index) => {
      const wrapper = document.createElement("div"); wrapper.className = "preview-image";
      if (["image/png", "image/jpeg"].includes(file.type)) {
        const image = document.createElement("img"); const url = URL.createObjectURL(file);
        urls.push(url); image.src = url; image.alt = file.name; wrapper.append(image);
      }
      const button = document.createElement("button"); button.type = "button";
      button.textContent = "移除图片"; button.setAttribute("aria-label", "移除 " + file.name);
      button.addEventListener("click", () => {
        const transfer = new DataTransfer();
        Array.from(input.files).filter((_, i) => i !== index).forEach((item) => transfer.items.add(item));
        input.files = transfer.files; input.dispatchEvent(new Event("change", { bubbles: true }));
      });
      wrapper.append(button); previews.append(wrapper);
    });
  }
  input.addEventListener("change", render);
});
window.addEventListener("pageshow", () => {
  document.querySelectorAll("button[data-original]").forEach((button) => {
    button.disabled = false; button.textContent = button.dataset.original;
  });
});
