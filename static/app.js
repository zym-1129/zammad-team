"use strict";
document.querySelector("[data-menu]")?.addEventListener("click", (event) => {
  const button = event.currentTarget;
  const open = button.getAttribute("aria-expanded") !== "true";
  button.setAttribute("aria-expanded", String(open));
  document.getElementById("navigation").classList.toggle("open", open);
});
document.querySelectorAll("form").forEach((form) => {
  let dirty = false;
  form.addEventListener("input", () => { dirty = true; });
  form.querySelector("[data-cancel]")?.addEventListener("click", (event) => {
    if (dirty && !window.confirm("有尚未保存的内容，确认放弃？")) event.preventDefault();
  });
  form.addEventListener("submit", (event) => {
    if (form.dataset.confirm && !window.confirm(form.dataset.confirm)) {
      event.preventDefault(); return;
    }
    dirty = false;
    form.querySelectorAll("button[type=submit]").forEach((button) => {
      button.disabled = true;
      button.dataset.original = button.textContent;
      button.textContent = "正在保存…";
    });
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
