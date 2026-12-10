(async () => {
  const statusEl = document.getElementById("checkoutStatus");
  const emailInput = document.getElementById("buyerEmail");
  const buttons = document.querySelectorAll(".buy-plan-btn");

  try {
    const h = await fetch("/api/health").then(r => r.json());
    if (!h.stripeConfigured && statusEl) {
      statusEl.textContent = "Modo demostración local activo (configura STRIPE_SECRET_KEY para cobrar en vivo).";
    }
  } catch {}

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
