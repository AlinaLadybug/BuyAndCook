import { useEffect, useRef, useState, type ComponentRef } from 'react';
import { AccessibilityInfo, Platform, Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import type { Client } from '../api';
import { addRow, addStep, checkDraft, saveProblem, type Draft, type Errors, type Row } from '../draft';
import { color, font } from '../theme';
import { Button, Field, Note, Title } from '../ui';

const question = 'Покинути сторінку? Набраний рецепт не збережеться.';

type Props = {
  client: Client;
  draft: Draft;
  onChange: (draft: Draft) => void;
  onSaved: (id: string) => void;
  onClose: () => void;
  /** While true the screen must not be left. */
  onBusy: (busy: boolean) => void;
  /** True while the person is asked whether to lose the typed recipe. */
  leaving: boolean;
  onLeave: () => void;
  onStay: () => void;
};

export function AddRecipeScreen({ client, draft, onChange, onSaved, onClose, onBusy, leaving, onLeave, onStay }: Props) {
  const [sending, setSending] = useState(false);
  // State lags behind a double tap.
  const sent = useRef(false);
  // The fields that the last press of "Зберегти" found wrong: a corrected one loses its error at once.
  const [wrong, setWrong] = useState<string[]>([]);
  const [problem, setProblem] = useState<{ text: string; field?: string }>();
  const found = checkDraft(draft).errors;
  const errors: Errors = Object.fromEntries(wrong.filter((key) => found[key]).map((key) => [key, found[key]]));
  if (problem?.field) errors[problem.field] = problem.text;
  const count = Object.keys(errors).length;
  const summary = problem?.text ?? (count ? `Перевір форму, помилок: ${count}. ${Object.values(errors)[0]}` : '');
  const editable = !sending;
  const scroll = useRef<ComponentRef<typeof ScrollView>>(null);
  // Counts the failed saves: each one brings the summary into view.
  const [failures, setFailures] = useState(0);
  // From a failed save to the next change of the draft: only then is the summary an alert.
  const [alerting, setAlerting] = useState(false);

  function fail() {
    setFailures((n) => n + 1);
    setAlerting(true);
  }

  useEffect(() => {
    if (!failures) return;
    // Not a live region: VoiceOver has none, and TalkBack can miss one that mounts with its text.
    // Here and not <Failure>: that one would announce every change of the summary while the fields are corrected.
    if (Platform.OS !== 'web') AccessibilityInfo.announceForAccessibilityWithOptions(summary, { queue: true });
    // The errors above push the summary down: scroll once they are laid out. It is at the end, with the button.
    const frame = requestAnimationFrame(() => scroll.current?.scrollToEnd());
    return () => cancelAnimationFrame(frame);
  }, [failures]);

  useEffect(() => {
    if (leaving && Platform.OS !== 'web') AccessibilityInfo.announceForAccessibilityWithOptions(question, { queue: true });
  }, [leaving]);

  function change(next: Draft) {
    setProblem(undefined);
    setAlerting(false);
    onChange(next);
  }
  const set = (patch: Partial<Draft>) => change({ ...draft, ...patch });
  const setRow = (id: number, patch: Partial<Row>) =>
    set({ ingredients: draft.ingredients.map((row) => (row.id === id ? { ...row, ...patch } : row)) });

  async function save() {
    if (sent.current) return;
    setProblem(undefined);
    const { recipe, errors: now } = checkDraft(draft);
    setWrong(Object.keys(now));
    if (Object.keys(now).length) return fail();
    sent.current = true;
    setSending(true);
    onBusy(true);
    try {
      const id = await client.addRecipe(recipe);
      onBusy(false);
      onSaved(id);
    } catch (error) {
      sent.current = false;
      setSending(false);
      onBusy(false);
      setProblem(saveProblem(error));
      fail();
    }
  }

  return (
    <View style={{ flex: 1 }}>
      <ScrollView ref={scroll} contentContainerStyle={styles.page} keyboardShouldPersistTaps="handled">
        <Pressable accessibilityRole="button" disabled={sending} onPress={onClose} style={styles.back}>
          <Text style={styles.backText}>← Усі рецепти</Text>
        </Pressable>
        <Title>Додати свій рецепт</Title>
        <Field label="Назва рецепта" value={draft.name} editable={editable} error={errors.name} onChangeText={(name) => set({ name })} />
        <Field
          label="Порції (не обов’язково)"
          value={draft.servings}
          editable={editable}
          error={errors.servings}
          keyboardType="number-pad"
          onChangeText={(servings) => set({ servings })}
        />
        <View style={styles.pair}>
          <View style={styles.half}>
            <Field label="Час: години" value={draft.hours} editable={editable} keyboardType="number-pad" onChangeText={(hours) => set({ hours })} />
          </View>
          <View style={styles.half}>
            <Field label="Час: хвилини" value={draft.minutes} editable={editable} keyboardType="number-pad" onChangeText={(minutes) => set({ minutes })} />
          </View>
        </View>
        {errors.time ? <Note tone="beet">{errors.time}</Note> : null}

        <Text style={styles.section}>Інгредієнти</Text>
        <Note>Одиниця, наприклад: г, кг, мл, л, шт, ст. л., ч. л. Без кількості буде «за смаком».</Note>
        {draft.ingredients.map((row, i) => (
          <View key={row.id} style={styles.card}>
            <Head
              title={`Інгредієнт ${i + 1}`}
              disabled={sending}
              onRemove={() => set({ ingredients: draft.ingredients.filter((x) => x.id !== row.id) })}
            />
            <Field
              label="Назва"
              accessibilityLabel={`Інгредієнт ${i + 1}: назва`}
              value={row.name}
              editable={editable}
              error={errors[`ing-${row.id}-name`]}
              onChangeText={(name) => setRow(row.id, { name })}
            />
            <View style={styles.pair}>
              <View style={styles.half}>
                <Field
                  label="Кількість"
                  accessibilityLabel={`Інгредієнт ${i + 1}: кількість`}
                  value={row.amount}
                  editable={editable}
                  error={errors[`ing-${row.id}-amount`]}
                  // Not "decimal-pad": it has no "/" for 1/2.
                  keyboardType="numbers-and-punctuation"
                  onChangeText={(amount) => setRow(row.id, { amount })}
                />
              </View>
              <View style={styles.half}>
                <Field
                  label="Одиниця"
                  accessibilityLabel={`Інгредієнт ${i + 1}: одиниця`}
                  value={row.unit}
                  editable={editable}
                  error={errors[`ing-${row.id}-unit`]}
                  autoCapitalize="none"
                  onChangeText={(unit) => setRow(row.id, { unit })}
                />
              </View>
            </View>
          </View>
        ))}
        {errors.ingredients ? <Note tone="beet">{errors.ingredients}</Note> : null}
        <Button label="Додати інгредієнт" tone="plain" disabled={sending} onPress={() => change(addRow(draft))} />

        <Text style={styles.section}>Приготування</Text>
        {draft.steps.map((step, i) => (
          <View key={step.id} style={styles.card}>
            <Head
              title={`Крок ${i + 1}`}
              disabled={sending}
              onRemove={() => set({ steps: draft.steps.filter((x) => x.id !== step.id) })}
            />
            <Field
              label="Що зробити"
              accessibilityLabel={`Крок ${i + 1}`}
              value={step.text}
              editable={editable}
              error={errors[`step-${step.id}`]}
              multiline
              onChangeText={(text) => set({ steps: draft.steps.map((x) => (x.id === step.id ? { ...x, text } : x)) })}
            />
          </View>
        ))}
        {errors.steps ? <Note tone="beet">{errors.steps}</Note> : null}
        <Button label="Додати крок" tone="plain" disabled={sending} onPress={() => change(addStep(draft))} />

        <Text style={styles.section}>Додатково, якщо хочеш</Text>
        <Field label="Автор" value={draft.author} editable={editable} onChangeText={(author) => set({ author })} />
        <Field
          label="Посилання на джерело"
          value={draft.sourceUrl}
          editable={editable}
          error={errors.source}
          autoCapitalize="none"
          autoCorrect={false}
          keyboardType="url"
          onChangeText={(sourceUrl) => set({ sourceUrl })}
        />
        {summary ? (
          // For the web, where the role announces: a new node per failed save, so the same text is read again.
          // The role goes with the first correction, or every new text would be read.
          <Text key={failures} accessibilityRole={alerting ? 'alert' : undefined} style={styles.summary}>
            {summary}
          </Text>
        ) : null}
        <Button label="Зберегти рецепт" tone="dill" busy={sending} onPress={save} />
      </ScrollView>
      {leaving ? (
        <View style={styles.leave}>
          <Text accessibilityRole="alert" style={styles.question}>
            {question}
          </Text>
          <Button label="Залишитися" tone="plain" onPress={onStay} />
          <Button label="Так, покинути" onPress={onLeave} />
        </View>
      ) : null}
    </View>
  );
}

function Head({ title, disabled, onRemove }: { title: string; disabled: boolean; onRemove: () => void }) {
  return (
    <View style={styles.head}>
      <Text style={styles.heading}>{title}</Text>
      <Pressable
        accessibilityRole="button"
        accessibilityLabel={`${title}: прибрати`}
        disabled={disabled}
        onPress={onRemove}
        style={styles.remove}
      >
        <Text style={styles.backText}>Прибрати</Text>
      </Pressable>
    </View>
  );
}

const styles = StyleSheet.create({
  page: { padding: 16, gap: 12, width: '100%', maxWidth: 620, alignSelf: 'center' },
  back: { alignSelf: 'flex-start', paddingVertical: 8 },
  backText: { fontFamily: font.strong, fontSize: 15, color: color.beet },
  section: { fontFamily: font.display, fontSize: 17, color: color.dill, marginTop: 12 },
  pair: { flexDirection: 'row', gap: 12 },
  half: { flex: 1, minWidth: 0 },
  card: { gap: 10, padding: 12, borderWidth: 2, borderColor: color.line, borderRadius: 16 },
  head: { flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between' },
  heading: { fontFamily: font.strong, fontSize: 16, color: color.ink },
  remove: { minHeight: 44, justifyContent: 'center', paddingHorizontal: 4 },
  summary: { fontFamily: font.strong, fontSize: 14, lineHeight: 20, color: color.beet },
  leave: { gap: 10, padding: 16, backgroundColor: color.card, borderTopWidth: 2, borderColor: color.ink },
  question: { fontFamily: font.strong, fontSize: 16, lineHeight: 22, color: color.ink },
});
