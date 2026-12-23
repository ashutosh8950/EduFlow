document.addEventListener("submit", (event) => {
	const form = event.target;
	const confirmation = form instanceof HTMLFormElement ? form.dataset.confirm : null;

	if (confirmation && !window.confirm(confirmation)) {
		event.preventDefault();
	}
});
