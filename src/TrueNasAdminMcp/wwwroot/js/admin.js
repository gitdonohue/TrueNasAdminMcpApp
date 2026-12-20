document.addEventListener('click', async (event) => {
  const copyButton = event.target.closest('[data-copy-target]');
  if (copyButton) {
    const input = document.getElementById(copyButton.dataset.copyTarget);
    if (input) {
      input.focus();
      input.select();
      try {
        await navigator.clipboard.writeText(input.value);
      } catch {
        document.execCommand('copy');
      }
      const original = copyButton.textContent;
      copyButton.textContent = 'Copied';
      setTimeout(() => { copyButton.textContent = original; }, 1800);
    }
  }

  const passwordButton = event.target.closest('[data-toggle-password]');
  if (passwordButton) {
    const input = document.getElementById(passwordButton.dataset.togglePassword);
    if (input) {
      const show = input.type === 'password';
      input.type = show ? 'text' : 'password';
      passwordButton.textContent = show ? 'Hide' : 'Show';
      passwordButton.setAttribute('aria-label', `${show ? 'Hide' : 'Show'} password or key`);
    }
  }

  const form = event.target.closest('form[data-confirm]');
  if (form && form.dataset.confirm && !form.dataset.confirmed) {
    event.preventDefault();
    if (window.confirm(form.dataset.confirm)) {
      form.dataset.confirmed = 'true';
      form.requestSubmit(event.submitter);
    }
  }
});

document.addEventListener('change', (event) => {
  if (event.target.matches('[data-auto-submit]')) {
    event.target.form.submit();
  }
});

function formatCountdown(milliseconds) {
  if (milliseconds <= 0) {
    return 'due now';
  }
  const totalSeconds = Math.ceil(milliseconds / 1000);
  const days = Math.floor(totalSeconds / 86400);
  const hours = Math.floor((totalSeconds % 86400) / 3600);
  const minutes = Math.floor((totalSeconds % 3600) / 60);
  const seconds = totalSeconds % 60;
  if (days > 0) {
    return hours > 0 ? `${days}d ${hours}h` : `${days}d`;
  }
  if (hours > 0) {
    return minutes > 0 ? `${hours}h ${minutes}m` : `${hours}h`;
  }
  if (minutes > 0) {
    return `${minutes}m ${seconds}s`;
  }
  return `${seconds}s`;
}

function updateCountdowns() {
  document.querySelectorAll('[data-countdown-utc]').forEach((element) => {
    const deadline = Date.parse(element.dataset.countdownUtc);
    if (Number.isNaN(deadline)) {
      return;
    }
    const remaining = deadline - Date.now();
    element.textContent = formatCountdown(remaining);
    if (remaining <= 0 && !element.dataset.reloadScheduled) {
      element.dataset.reloadScheduled = 'true';
      setTimeout(() => window.location.reload(), 1500);
    }
  });
}

if (document.querySelector('[data-countdown-utc]')) {
  updateCountdowns();
  setInterval(updateCountdowns, 1000);
}
