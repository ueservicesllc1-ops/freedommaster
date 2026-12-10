(() => {
  // ---------- Interactive Hero Screenshot Carousel ----------
  const slides = Array.from(document.querySelectorAll(".carousel-slide"));
  const tabs = Array.from(document.querySelectorAll(".c-tab"));
  const dots = Array.from(document.querySelectorAll(".c-dot"));
  const titleEl = document.getElementById("cTitle");
  const descEl = document.getElementById("cDesc");
  const shell = document.getElementById("heroCarousel");
  let idx = 0;
  let timer = null;

  function showSlide(next) {
    if (!slides.length) return;
    idx = (next + slides.length) % slides.length;
    slides.forEach((s, i) => s.classList.toggle("active", i === idx));
    tabs.forEach((t, i) => t.classList.toggle("active", i === idx));
    dots.forEach((d, i) => d.classList.toggle("active", i === idx));
    const cur = slides[idx];
    if (titleEl) titleEl.textContent = cur.getAttribute("data-title") || "";
    if (descEl) descEl.textContent = cur.getAttribute("data-desc") || "";
  }

  function startAuto() {
    stopAuto();
    timer = setInterval(() => showSlide(idx + 1), 5500);
  }
  function stopAuto() { if (timer) { clearInterval(timer); timer = null; } }

  document.getElementById("cPrev")?.addEventListener("click", () => { showSlide(idx - 1); startAuto(); });
  document.getElementById("cNext")?.addEventListener("click", () => { showSlide(idx + 1); startAuto(); });
  tabs.forEach(t => t.addEventListener("click", () => { showSlide(Number(t.dataset.slide)); startAuto(); }));
  dots.forEach(d => d.addEventListener("click", () => { showSlide(Number(d.dataset.slide)); startAuto(); }));
  shell?.addEventListener("mouseenter", stopAuto);
  shell?.addEventListener("mouseleave", startAuto);
  if (slides.length) startAuto();

  // ---------- Stripe Subscription Checkout ----------
  const statusEl = document.getElementById("checkoutStatus");
  const emailInput = document.getElementById("buyerEmail");
  const buttons = document.querySelectorAll(".buy-plan-btn");

  fetch("/api/health").then(r => r.json()).then(h => {
    if (!h.stripeConfigured && statusEl) {
      statusEl.textContent = "Modo demostración local activo (configura STRIPE_SECRET_KEY para cobrar en vivo).";
    }
  }).catch(() => {});

  buttons.forEach(btn => {
    btn.addEventListener("click", async () => {
      const plan = btn.getAttribute("data-plan") || "annual";
      const email = (emailInput?.value || "").trim();
      if (!email || !email.includes("@")) {
        statusEl.className = "status-msg status-err";
        statusEl.textContent = "Ingresa primero tu correo electrónico arriba para registrar tu licencia.";
        emailInput?.focus();
        return;
      }

      const originalText = btn.textContent;
      buttons.forEach(b => b.disabled = true);
      btn.textContent = "Abriendo Stripe Checkout…";
      statusEl.className = "status-msg";
      statusEl.textContent = "";
      try {
        const res = await fetch("/api/checkout", {
          method: "POST",
          headers: { "Content-Type": "application/json" },
          body: JSON.stringify({ email, plan }),
        });
        const data = await res.json();
        if (!res.ok) throw new Error(data.error || "Error al iniciar checkout en Stripe");
        window.location.href = data.checkoutUrl;
      } catch (err) {
        statusEl.className = "status-msg status-err";
        statusEl.textContent = err.message;
        buttons.forEach(b => b.disabled = false);
        btn.textContent = originalText;
      }
    });
  });
})();
