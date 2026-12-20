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
      passwordButton.setAttribute('aria-label', `${show ? 'Hide' : 'Show'} bearer key`);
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
