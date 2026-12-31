import { useCallback, useRef, useState, type ComponentRef, type Ref } from 'react';
import { AccessibilityInfo, Linking, Platform, Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { sourceName, type Client } from '../api';
import { duration, known, mostServings, resetTarget, scale, stepsNote } from '../servings';
import { amount, errorText, plural } from '../text';
import { color, font } from '../theme';
import { Button, Failure, Loading, Note, Picture, Title, useLoad } from '../ui';

type Props = {
  client: Client;
  id: string;
  /** Undefined until the plan has loaded. */
  inPlan: boolean | undefined;
  planError?: string;
  reloadPlan: () => void;
  onToggle: (add: boolean) => Promise<void>;
  onBack: () => void;
  /** While true the screen must not be left. */
  onBusy: (busy: boolean) => void;
  onDeleted: () => void;
};

export function RecipeScreen({ client, id, inPlan, planError, reloadPlan, onToggle, onBack, onBusy, onDeleted }: Props) {
  const { data, error, reload } = useLoad(useCallback(() => client.recipe(id), [client, id]));
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState('');
  const [confirming, setConfirming] = useState(false);
  const [deleting, setDeleting] = useState(false);
  const [deleteError, setDeleteError] = useState('');
  const site = sourceName(data?.sourceUrl ?? null);
  // Chosen on this screen; null: as the recipe is written.
  const [servings, setServings] = useState<number | null>(null);
  const fewer = useRef<ComponentRef<typeof View>>(null);
  const more = useRef<ComponentRef<typeof View>>(null);
  const written = known(data?.servings); // 0: unknown
  const chosen = servings ?? written;
  const changed = chosen !== written;
  const minutes = known(data?.totalMinutes);
  const portions = (n: number) => plural(n, 'порція', 'порції', 'порцій');

  function choose(next: number) {
    setServings(next);
    // VoiceOver has no live regions.
    if (Platform.OS === 'ios') AccessibilityInfo.announceForAccessibility(portions(next));
  }

  // "Як у рецепті" goes away when pressed, so the focus moves to a stepper button.
  function reset() {
    setServings(null);
    // After the render: a disabled button cannot take focus.
    requestAnimationFrame(() => {
      const target = (resetTarget(written) === 'fewer' ? fewer : more).current;
      if (!target) return;
      if (Platform.OS === 'web') return target.focus();
      // focus() does not move VoiceOver or TalkBack.
      AccessibilityInfo.sendAccessibilityEvent(target, 'focus');
      // Queued, so that the focus move does not cut it off.
      if (Platform.OS === 'ios') AccessibilityInfo.announceForAccessibilityWithOptions(portions(written), { queue: true });
    });
  }

  async function toggle() {
    setBusy(true);
    setFailure('');
    try {
      await onToggle(!inPlan);
    } catch (e) {
      setFailure(errorText(e));
    }
    setBusy(false);
  }

  async function remove() {
    setDeleting(true);
    onBusy(true);
    setDeleteError('');
    try {
      await client.deleteRecipe(id);
      onBusy(false);
      onDeleted();
    } catch {
      onBusy(false);
      setDeleting(false);
      setDeleteError('Не вдалося видалити рецепт. Спробуй ще раз.');
    }
  }

  return (
    <ScrollView contentContainerStyle={styles.page}>
      <Pressable accessibilityRole="button" onPress={onBack} style={styles.back}>
        <Text style={styles.backText}>← Усі рецепти</Text>
      </Pressable>
      {!data ? (
        <Loading error={error} reload={reload} />
      ) : (
        <>
          <View style={styles.frame}>
            <Picture uri={data.imageUrl} name={data.name} height={220} />
          </View>
          <Title>{data.name}</Title>
          {data.author ? <Note>Автор: {data.author}</Note> : null}
          {minutes ? <Note>{duration(minutes)}</Note> : null}
          {inPlan === undefined ? (
            <Loading error={planError} reload={reloadPlan} />
          ) : (
            <Button
              label={inPlan ? 'Прибрати з плану' : 'Додати в план'}
              tone={inPlan ? 'plain' : 'dill'}
              busy={busy}
              onPress={toggle}
            />
          )}
          {failure ? <Failure>{failure}</Failure> : null}
          <Text style={styles.section}>Інгредієнти</Text>
          {written && data.ingredients.length ? (
            <>
              <View style={styles.portions}>
                <View role="group" aria-label="Порції" style={styles.stepper}>
                  <Step
                    ref={fewer}
                    glyph="−"
                    label="Менше порцій"
                    disabled={chosen <= 1}
                    onPress={() => choose(chosen - 1)}
                  />
                  <Text accessibilityLiveRegion="polite" style={styles.count}>
                    {portions(chosen)}
                  </Text>
                  <Step
                    ref={more}
                    glyph="+"
                    label="Більше порцій"
                    disabled={chosen >= mostServings(written)}
                    onPress={() => choose(chosen + 1)}
                  />
                </View>
                {changed ? (
                  <Button
                    label={`Як у рецепті (${written})`}
                    tone="plain"
                    onPress={reset}
                  />
                ) : null}
              </View>
              {changed ? <Note>Ці порції лише для перегляду рецепта. Порції для списку покупок задаються в календарі.</Note> : null}
            </>
          ) : null}
          {data.ingredients.map((item, i) => {
            const scaled = scale(item.quantity, item.unit, written, chosen);
            return (
              <View key={i} style={styles.ingredient}>
                <Text style={styles.text}>{item.name}</Text>
                <View style={styles.amounts}>
                  <Text style={styles.amount}>{scaled.mark + amount(scaled.quantity, scaled.unit)}</Text>
                  {changed && !(item.quantity > 0) ? <Note>без перерахунку</Note> : null}
                </View>
              </View>
            );
          })}
          {data.steps.length ? <Text style={styles.section}>Приготування</Text> : null}
          {data.steps.length && changed ? <Note>{stepsNote(written)}</Note> : null}
          {data.steps.map((step, i) => (
            <View key={i} style={styles.step}>
              <Text style={styles.number}>{i + 1}</Text>
              <Text style={[styles.text, { flex: 1 }]}>{step}</Text>
            </View>
          ))}
          {site ? (
            <Button label={`Рецепт на ${site}`} tone="plain" onPress={() => Linking.openURL(data.sourceUrl!)} />
          ) : null}
          {!data.isOwn ? null : confirming ? (
            <View style={styles.confirm}>
              <Text style={styles.text}>
                Видалити «{data.name}»? Рецепт зникне також із плану, календаря та збережених. Повернути його не вийде.
              </Text>
              <Button label="Так, видалити" busy={deleting} onPress={remove} />
              <Button
                label="Скасувати"
                tone="plain"
                disabled={deleting}
                onPress={() => {
                  setConfirming(false);
                  // Kept, it would be announced again when the panel reopens.
                  setDeleteError('');
                }}
              />
              {deleteError ? <Failure>{deleteError}</Failure> : null}
            </View>
          ) : (
            <Button label="Видалити рецепт" tone="plain" onPress={() => setConfirming(true)} />
          )}
        </>
      )}
    </ScrollView>
  );
}

type StepProps = { glyph: string; label: string; disabled: boolean; onPress: () => void; ref?: Ref<ComponentRef<typeof View>> };

function Step({ glyph, label, disabled, onPress, ref }: StepProps) {
  return (
    <Pressable
      ref={ref}
      accessibilityRole="button"
      accessibilityLabel={label}
      disabled={disabled}
      onPress={onPress}
      style={[styles.round, disabled && { opacity: 0.4 }]}
    >
      <Text style={styles.glyph}>{glyph}</Text>
    </Pressable>
  );
}

const styles = StyleSheet.create({
  page: { padding: 16, gap: 12, width: '100%', maxWidth: 620, alignSelf: 'center' },
  back: { alignSelf: 'flex-start', paddingVertical: 8 },
  backText: { fontFamily: font.strong, fontSize: 15, color: color.beet },
  frame: { borderWidth: 2, borderColor: color.ink, borderRadius: 18, overflow: 'hidden' },
  section: { fontFamily: font.display, fontSize: 17, color: color.dill, marginTop: 12 },
  ingredient: {
    flexDirection: 'row',
    justifyContent: 'space-between',
    gap: 12,
    borderBottomWidth: 1,
    borderStyle: 'dashed',
    borderColor: color.line,
    paddingBottom: 8,
  },
  text: { fontFamily: font.body, fontSize: 16, lineHeight: 23, color: color.ink, flexShrink: 1 },
  portions: { flexDirection: 'row', flexWrap: 'wrap', alignItems: 'center', gap: 12 },
  stepper: { flexDirection: 'row', alignItems: 'center', gap: 12, maxWidth: '100%' },
  round: {
    minWidth: 48,
    minHeight: 48,
    borderRadius: 999,
    borderWidth: 2,
    borderColor: color.ink,
    backgroundColor: color.card,
    alignItems: 'center',
    justifyContent: 'center',
  },
  glyph: { fontFamily: font.strong, fontSize: 22, color: color.ink },
  count: { fontFamily: font.strong, fontSize: 16, color: color.ink, minWidth: 96, flexShrink: 1, textAlign: 'center' },
  amounts: { flexShrink: 0, maxWidth: '60%', alignItems: 'flex-end' },
  amount: { fontFamily: font.strong, fontSize: 15, color: color.ink },
  step: { flexDirection: 'row', gap: 12 },
  confirm: { gap: 12, padding: 16, borderWidth: 2, borderColor: color.ink, borderRadius: 16, backgroundColor: color.card },
  number: { fontFamily: font.display, fontSize: 18, color: color.beet, minWidth: 24 },
});
