import { useCallback, useState } from 'react';
import { Linking, Pressable, ScrollView, StyleSheet, Text, View } from 'react-native';
import { sourceName, type Client } from '../api';
import { amount, errorText } from '../text';
import { color, font } from '../theme';
import { Button, Loading, Note, Picture, Title, useLoad } from '../ui';

type Props = {
  client: Client;
  id: string;
  /** Undefined until the plan has loaded. */
  inPlan: boolean | undefined;
  planError?: string;
  reloadPlan: () => void;
  onToggle: (add: boolean) => Promise<void>;
  onBack: () => void;
};

export function RecipeScreen({ client, id, inPlan, planError, reloadPlan, onToggle, onBack }: Props) {
  const { data, error, reload } = useLoad(useCallback(() => client.recipe(id), [client, id]));
  const [busy, setBusy] = useState(false);
  const [failure, setFailure] = useState('');
  const site = sourceName(data?.sourceUrl ?? null);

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
          {failure ? <Note tone="beet">{failure}</Note> : null}
          <Text style={styles.section}>Інгредієнти</Text>
          {data.ingredients.map((item, i) => (
            <View key={i} style={styles.ingredient}>
              <Text style={styles.text}>{item.name}</Text>
              <Text style={styles.amount}>{amount(item.quantity, item.unit)}</Text>
            </View>
          ))}
          {data.steps.length ? <Text style={styles.section}>Приготування</Text> : null}
          {data.steps.map((step, i) => (
            <View key={i} style={styles.step}>
              <Text style={styles.number}>{i + 1}</Text>
              <Text style={[styles.text, { flex: 1 }]}>{step}</Text>
            </View>
          ))}
          {site ? (
            <Button label={`Рецепт на ${site}`} tone="plain" onPress={() => Linking.openURL(data.sourceUrl!)} />
          ) : null}
        </>
      )}
    </ScrollView>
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
  amount: { fontFamily: font.strong, fontSize: 15, color: color.ink },
  step: { flexDirection: 'row', gap: 12 },
  number: { fontFamily: font.display, fontSize: 18, color: color.beet, minWidth: 24 },
});
