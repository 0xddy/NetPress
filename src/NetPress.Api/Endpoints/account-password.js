for (const form of document.querySelectorAll("form[data-np-account-password]")) {
  const password = form.querySelector('input[name="password"]');
  const confirmation = form.querySelector('input[name="password2"]');
  const reveal = form.querySelector("[data-np-account-reveal]");
  const generate = form.querySelector("[data-np-account-generate]");
  const strength = form.querySelector("[data-np-account-strength]");
  if (!password || !confirmation || !reveal || !generate || !strength) continue;

  const update = () => {
    const value = password.value;
    if (!value) {
      strength.textContent = "";
      return;
    }
    const kinds = [/[a-z]/u, /[A-Z]/u, /\d/u, /[^a-zA-Z0-9]/u].filter(pattern => pattern.test(value)).length;
    const strong = value.length >= 14 && new Set(value).size >= 8 && (kinds >= 3 || value.length >= 20);
    const grade = strong ? "strong" : value.length >= 10 && kinds >= 2 ? "medium" : "weak";
    strength.textContent = strength.dataset[grade];
  };
  const setVisibility = shown => {
    password.type = shown ? "text" : "password";
    reveal.textContent = shown ? reveal.dataset.hide : reveal.dataset.show;
    reveal.setAttribute("aria-pressed", String(shown));
  };

  reveal.hidden = false;
  reveal.addEventListener("click", () => setVisibility(password.type === "password"));
  password.addEventListener("input", update);
  password.addEventListener("change", update);
  strength.hidden = false;
  update();
  if (window.crypto?.getRandomValues) {
    const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789!@";
    generate.hidden = false;
    generate.addEventListener("click", () => {
      let value;
      do {
        const bytes = crypto.getRandomValues(new Uint8Array(24));
        value = Array.from(bytes, byte => alphabet[byte & 63]).join("");
      } while (!/[A-Z]/u.test(value) || !/[a-z]/u.test(value) || !/\d/u.test(value) || !/[!@]/u.test(value));
      password.value = value;
      confirmation.value = value;
      setVisibility(true);
      update();
      password.focus();
      password.select();
    });
  }
}
