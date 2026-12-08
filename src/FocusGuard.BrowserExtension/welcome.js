const step = document.querySelector("#step-connected");
const title = document.querySelector("#connect-title");
const detail = document.querySelector("#connect-detail");
const errorText = document.querySelector("#error");
const retry = document.querySelector("#retry");

async function run() {
  retry.hidden = true;
  errorText.hidden = true;
  title.textContent = "Connecting to Whitelist Lock In…";
  try {
    const result = await connectToDesktop();
    step.classList.add("done");
    step.querySelector(".mark").textContent = "✓";
    title.textContent = "Connected to the desktop app";
    detail.textContent = result.desktopSession?.active
      ? "Your current session's website rules are active now."
      : "You're ready. Start a session in Whitelist Lock In and websites will follow it.";
  } catch (error) {
    title.textContent = "Not connected yet";
    detail.textContent = error.message;
    errorText.textContent = error.detail || "";
    errorText.hidden = !error.detail;
    retry.hidden = false;
  }
}

retry.addEventListener("click", run);
run();
