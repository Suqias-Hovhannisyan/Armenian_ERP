window.openPurchaseProductDialog = function (dialog) {
    dialog.addEventListener("cancel", event => {
        event.preventDefault();
        dialog.querySelector("[data-cancel]").click();
    });
    dialog.showModal();
};
