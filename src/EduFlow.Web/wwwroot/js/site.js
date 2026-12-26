document.addEventListener("submit", (event) => {
	const form = event.target;
	const confirmation = form instanceof HTMLFormElement ? form.dataset.confirm : null;

	if (confirmation && !window.confirm(confirmation)) {
		event.preventDefault();
	}
});

document.querySelectorAll("[data-seat-plan]").forEach((form) => {
	const total = form.querySelector("[data-seat-total]");
	const reserved = form.querySelectorAll("[data-seat-reserved]");
	const general = form.querySelector("[data-seat-general]");

	if (!total || !general) return;

	const updateGeneralSeats = () => {
		const totalSeats = Number.parseInt(total.value, 10) || 0;
		const reservedSeats = Array.from(reserved)
			.reduce((sum, input) => sum + (Number.parseInt(input.value, 10) || 0), 0);
		general.textContent = String(totalSeats - reservedSeats);
	};

	total.addEventListener("input", updateGeneralSeats);
	reserved.forEach((input) => input.addEventListener("input", updateGeneralSeats));
});
