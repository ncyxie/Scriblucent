/**
 * The app's messages in the order it sent them. A long one comes as text through shared memory, an
 * event of its own that may arrive sooner or later than the messages around it: the plain string
 * sent right after it (WebEditorSurface.Send) holds its place among them.
 */
export function inHostOrder<Message>(receive: (message: Message) => void) {
  const waiting: unknown[] = [];
  const texts: string[] = [];
  const deliver = () => {
    while (waiting.length && (typeof waiting[0] !== 'string' || texts.length)) {
      const next = waiting.shift();
      receive((typeof next === 'string' ? JSON.parse(texts.shift()!) : next) as Message);
    }
  };
  return {
    message(data: unknown) { waiting.push(data); deliver(); },
    text(text: string) { texts.push(text); deliver(); },
  };
}
