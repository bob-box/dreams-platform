// "Add dreamer" modal (_AddDreamerModal.cshtml), shared by the Create and Edit dream pages.

async function readDreamerError(response) {
    const fallback = 'Unable to add the dreamer. Please reload the page and try again.';
    if (!(response.headers.get('Content-Type') ?? '').includes('json')) {
        return fallback;
    }
    try {
        // Either a plain message or a ProblemDetails object
        const error = await response.json();
        return (typeof error === 'string' ? error : error?.detail) || fallback;
    } catch {
        return fallback;
    }
}

async function addDreamer() {
    const modal = document.getElementById('add-dreamer-modal');
    const emailInput = document.getElementById('dreamer-email');
    const validation = document.getElementById('dreamer-email-validation');
    const email = emailInput.value.trim();
    if (!email) {
        return;
    }

    validation.innerText = '';
    try {
        const response = await fetch(modal.dataset.findDreamerUrl, {
            method: 'POST',
            body: JSON.stringify({ dreamID: Number(modal.dataset.dreamId), email: email }),
            headers: {
                'Accept': 'application/json',
                'Content-Type': 'application/json',
                'RequestVerificationToken': document.querySelector('input[name="__RequestVerificationToken"]').value,
                // Makes an expired session return 401 instead of redirecting to the login page
                'X-Requested-With': 'XMLHttpRequest'
            }
        });
        if (!response.ok) {
            throw new Error(await readDreamerError(response));
        }

        const row = document.createElement('template');
        row.innerHTML = await response.text();

        // Dreamers added since the page was loaded are not known by the server yet
        const tbody = document.querySelector('table.dreamers-table tbody');
        const userId = row.content.querySelector('input[name$=".UserID"]').value;
        const isAlreadyAdded = [...tbody.querySelectorAll('input[name$=".UserID"]')]
            .some(input => input.value === userId);
        if (isAlreadyAdded) {
            throw new Error('This user is already a dreamer for this dream.');
        }

        tbody.append(row.content);
        bootstrap.Modal.getInstance(modal).hide();
        emailInput.value = '';
    } catch (error) {
        validation.innerText = error.message;
    }
}

document.getElementById('add-dreamer-modal').addEventListener('shown.bs.modal', () => {
    document.getElementById('dreamer-email').focus();
});
document.getElementById('add-dreamer-modal').addEventListener('hidden.bs.modal', () => {
    document.getElementById('dreamer-email-validation').innerText = '';
});
