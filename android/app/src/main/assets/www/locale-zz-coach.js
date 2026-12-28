'use strict';
// PhoneBox interface translations for the Call coach widget and its settings.
// Loads after locale-zz-night.js and uses its deep merge (check-release.py parses the literal below).
window.PhoneBoxLocaleData = Object.assign(pbNightMerge(window.PhoneBoxLocaleData || {}, {
  "en": {
    "strings": {
      "s.coach.title": "Call coach",
      "s.coach.hint": "For the Call coach widget: while a call plays on this computer, the phone shows what the others said, a question to ask next and the topics still open. It hears only what this computer plays, starts only on a tap, and keeps nothing. It needs an OpenAI-compatible speech server (such as whisper.cpp on this computer) and, for the questions, a chat server (such as Ollama or LM Studio). Tell everyone in the call first: in many places the law asks for it.",
      "s.coach.speechUrl": "Speech server address (empty = off)",
      "s.coach.chatUrl": "Chat server address (empty = no suggested questions)",
      "s.coach.model": "Model",
      "s.coach.key": "API key (only if the server needs one)",
      "s.coach.keyRemove": "Remove the saved key",
      "s.coach.allowOnline": "Allow servers on the internet: the other people's voices or words are then sent there",
      "w.coach.hears": "Hears what this computer plays, not your microphone",
      "w.coach.tell": "Say first: “A helper listens to this call and shows me questions. Is that OK with everyone?”",
      "w.coach.local": "Stays on your network",
      "w.coach.online": "Sent to {hosts}",
      "w.coach.start": "Everyone agreed. Start",
      "w.coach.stop": "Stop",
      "w.coach.listening": "Listening",
      "w.coach.said": "They said",
      "w.coach.ask": "Ask next",
      "w.coach.next": "Next question",
      "w.coach.waiting": "Waiting for someone to speak",
      "w.coach.thinking": "Finding a question…",
      "w.coach.ended": "Stopped. What was said is gone.",
      "w.coach.done": "Done",
      "w.coach.off": "Turn on “Let this phone start listening” in this widget's options",
      "w.coach.setup": "Add a speech server in Settings › General › Call coach",
      "w.coach.blocked": "The server is on the internet. Allow it in Settings › General › Call coach",
      "w.coach.busy": "Another phone is listening",
      "w.coach.err.key": "The server refused the key",
      "w.coach.err.limit": "The server's limit is reached",
      "w.coach.err.speech": "The speech server does not answer",
      "w.coach.err.chat": "The chat server does not answer",
      "w.coach.err.slow": "The chat model is too slow. Pick a smaller one that does not think first",
      "w.coach.err.sound": "Can't hear this computer's sound"
    }
  }
}));
