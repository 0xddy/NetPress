(() => {
  const backgrounds = document.querySelectorAll("[data-np-deferred-background]");
  const reveal = (element) => {
    element.style.setProperty("background-image", "var(--np-deferred-background)");
    element.removeAttribute("data-np-deferred-background");
  };

  if ("IntersectionObserver" in window) {
    const observer = new IntersectionObserver((entries) => {
      for (const { isIntersecting, target } of entries) {
        if (isIntersecting) {
          reveal(target);
          observer.unobserve(target);
        }
      }
    }, { rootMargin: "300px 0px" });
    backgrounds.forEach((element) => observer.observe(element));
  } else {
    backgrounds.forEach(reveal);
  }
})();
