import { EmailLayout } from './lib/layout';
import { Headline, Lead, Paragraph } from './lib/typography';
import { ReceiptCard } from './lib/receipt-card';
import { CallToAction } from './lib/call-to-action';

interface PenaltyPaymentFailedEmailProps {
  baseUrl: string;
  userName: string;
  supportEmail: string;
  amount: string;
  charityName: string;
  habitName: string;
  attemptDate: string;
}

export const PenaltyPaymentFailedEmail = ({
  baseUrl = '{{ baseUrl }}',
  userName = '{{ userName }}',
  supportEmail = '{{ supportEmail }}',
  amount = '{{ amount }}',
  charityName = '{{ charityName }}',
  habitName = '{{ habitName }}',
  attemptDate = '{{ attemptDate }}',
}: PenaltyPaymentFailedEmailProps) => {
  return (
    <EmailLayout
      baseUrl={baseUrl}
      supportEmail={supportEmail}
      subject="Your LazyTax stake payment didn't go through"
      previewText={`We could not charge your ${amount} stake. Please check your card.`}
    >
      <Headline>Your stake payment didn&apos;t go through</Headline>
      <Lead>
        Hi {userName}, you missed <b>{habitName}</b>. We tried to charge the stake you set, but it didn&apos;t work. It
        was meant for <b>{charityName}</b>.
      </Lead>
      <ReceiptCard
        baseUrl={baseUrl}
        wisp="puzzled"
        amount={amount}
        amountLabel="Not paid yet"
        rows={[
          { label: 'Habit', value: habitName },
          { label: 'Last try', value: attemptDate },
        ]}
      />
      <CallToAction buttonText="Update payment method" buttonUrl={`${baseUrl}/billing`} />
      <Paragraph>
        <b>What happens next?</b> We have stopped trying for now. When you add a new card, we will try this charge
        again.
      </Paragraph>
      <Paragraph>There are no late fees. We don&apos;t use debt collectors.</Paragraph>
    </EmailLayout>
  );
};

PenaltyPaymentFailedEmail.PreviewProps = {
  baseUrl: 'https://lazytax.club',
  userName: 'Sarah',
  supportEmail: 'support@lazytax.club',
  amount: '$5.00',
  charityName: 'Doctors Without Borders',
  habitName: 'Morning run',
  attemptDate: '12 July 2026',
} as PenaltyPaymentFailedEmailProps;

export default PenaltyPaymentFailedEmail;
