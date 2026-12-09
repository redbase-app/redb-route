using redb.Route.Kafka;

namespace redb.Route.Tests.Kafka;

public sealed class KafkaEndpointOptionsTests
{
    [Fact]
    public void Defaults_AreReasonable()
    {
        var opts = new KafkaEndpointOptions();

        opts.Brokers.Should().BeEmpty();
        opts.SecurityProtocol.Should().Be("Plaintext");
        opts.AutoOffsetReset.Should().Be("Latest");
        opts.Batching.Should().BeFalse();
        opts.MaxBatchMessages.Should().BeNull();
        opts.BatchingIntervalMs.Should().BeNull();
        opts.PollTimeoutMs.Should().Be(1000);
        opts.BreakOnFirstError.Should().BeFalse();
        opts.TopicIsPattern.Should().BeFalse();
        opts.Acks.Should().Be("All", "as in the Kafka 3 client and Camel 4");
        opts.EnableIdempotence.Should().BeNull("unset, idempotence follows acks");
        opts.Retries.Should().Be(3);
        opts.RecordMetadata.Should().BeFalse();
        opts.Transacted.Should().BeNull("unset, a producer follows the enclosing .Transacted() block");
        // TransactionIdPrefix removed: transactional.id is deliberately never set, the value was discarded
    }

    [Fact]
    public void Validate_NoBrokers_Throws()
    {
        var opts = new KafkaEndpointOptions { Brokers = "" };
        var act = () => opts.Validate();
        act.Should().Throw<ArgumentException>().WithMessage("*brokers*");
    }

    [Fact]
    public void ResolveBatch_ZeroMaxBatchMessages_Throws()
    {
        var opts = new KafkaEndpointOptions { Brokers = "localhost:9092", Batching = true, MaxBatchMessages = 0 };
        var act = () => opts.ResolveBatch("kafka://t");
        act.Should().Throw<InvalidOperationException>().WithMessage("*kafka://t*maxBatchMessages*");
    }

    [Fact]
    public void ResolveBatch_DefaultsTo500_IdleTimeoutFromPollTimeoutMs()
    {
        var opts = new KafkaEndpointOptions { Brokers = "localhost:9092", Batching = true, PollTimeoutMs = 300 };
        opts.ResolveBatch("kafka://t");
        opts.Batch!.MaxMessages.Should().Be(500);
        opts.Batch.PollTimeout.Should().Be(TimeSpan.FromMilliseconds(300));
        opts.Batch.Interval.Should().BeNull();
    }

    [Fact]
    public void ResolveBatch_SingleRecordMode_IsNull()
    {
        var opts = new KafkaEndpointOptions { Brokers = "localhost:9092" };
        opts.ResolveBatch("kafka://t");
        opts.Batch.Should().BeNull();
    }

    [Fact]
    public void Validate_NegativePollTimeoutMs_Throws()
    {
        var opts = new KafkaEndpointOptions { Brokers = "localhost:9092", PollTimeoutMs = -1 };
        var act = () => opts.Validate();
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Validate_NegativeRetries_Throws()
    {
        var opts = new KafkaEndpointOptions { Brokers = "localhost:9092", Retries = -1 };
        var act = () => opts.Validate();
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Validate_ValidOptions_DoesNotThrow()
    {
        var opts = new KafkaEndpointOptions
        {
            Brokers = "localhost:9092",
            GroupId = "test-group",
            Batching = true,
            MaxBatchMessages = 100,
            PollTimeoutMs = 500,
            Retries = 5
        };

        var act = () => opts.Validate();
        act.Should().NotThrow();
    }

    [Fact]
    public void BuildConsumerConfig_SetsBootstrapServers()
    {
        var opts = new KafkaEndpointOptions { Brokers = "b1:9092,b2:9092", GroupId = "grp1" };
        var config = opts.BuildConsumerConfig();

        config.BootstrapServers.Should().Be("b1:9092,b2:9092");
        config.GroupId.Should().Be("grp1");
        config.EnableAutoCommit.Should().BeFalse();
    }

    [Fact]
    public void BuildConsumerConfig_ParsesAutoOffsetReset()
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", GroupId = "g", AutoOffsetReset = "Earliest" };
        var config = opts.BuildConsumerConfig();
        config.AutoOffsetReset.Should().Be(Confluent.Kafka.AutoOffsetReset.Earliest);
    }

    [Fact]
    public void BuildProducerConfig_SetsAcksAndRetries()
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", Acks = "All", Retries = 10 };
        var config = opts.BuildProducerConfig();

        config.Acks.Should().Be(Confluent.Kafka.Acks.All);
        config.MessageSendMaxRetries.Should().Be(10);
    }

    // ── acks=all and an idempotent producer by default, as in the Kafka 3 client and Camel 4 ──

    [Fact]
    public void BuildProducerConfig_Default_IsAcksAllAndIdempotent()
    {
        var config = new KafkaEndpointOptions { Brokers = "x:9092" }.BuildProducerConfig();

        config.Acks.Should().Be(Confluent.Kafka.Acks.All);
        config.EnableIdempotence.Should().BeTrue();
    }

    [Fact]
    public void BuildProducerConfig_AcksLeader_IsNotIdempotent()
    {
        var config = new KafkaEndpointOptions { Brokers = "x:9092", Acks = "leader" }.BuildProducerConfig();

        config.Acks.Should().Be(Confluent.Kafka.Acks.Leader);
        config.EnableIdempotence.Should().BeFalse("an idempotent producer needs acks=all");
    }

    [Fact]
    public void BuildProducerConfig_IdempotenceOff_KeepsAcksAll()
    {
        var config = new KafkaEndpointOptions { Brokers = "x:9092", EnableIdempotence = false }.BuildProducerConfig();

        config.Acks.Should().Be(Confluent.Kafka.Acks.All);
        config.EnableIdempotence.Should().BeFalse();
    }

    [Fact]
    public void Validate_IdempotenceWithoutAcksAll_Throws()
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", Acks = "leader", EnableIdempotence = true };

        var act = opts.Validate;

        act.Should().Throw<ArgumentException>().WithMessage("*enableIdempotence*acks*all*");
    }

    [Fact]
    public void Validate_TransactedWithAcksLeader_Throws()
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", Acks = "leader", Transacted = true };

        var act = opts.Validate;

        act.Should().Throw<ArgumentException>("the explicit acks would be overridden without a word")
            .WithMessage("*transacted*acks*all*");
    }

    [Fact]
    public void Factory_DefaultsToAcksAll()
    {
        new KafkaConnectionFactory().Acks.Should().Be("All");
    }

    [Fact]
    public void BuildProducerConfig_Transacted_EnablesIdempotence()
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", Transacted = true };
        var config = opts.BuildProducerConfig();

        // `transacted=true` is deferred-idempotent, NOT Kafka EOS: BuildProducerConfig deliberately
        // enables idempotence + Acks.All but does NOT set transactional.id — configuring one would put
        // librdkafka into transactional mode requiring BeginTransaction/Commit around every Produce,
        // which the connector does not implement (a deferred Produce would throw "Local: Erroneous
        // state"). See redb.Route.Kafka/KafkaEndpointOptions.BuildProducerConfig; Kafka transactions are the
        // separate transactionalIdPrefix option.
        config.EnableIdempotence.Should().BeTrue();
        config.Acks.Should().Be(Confluent.Kafka.Acks.All);
        config.TransactionalId.Should().BeNull("transactional.id must stay unset in deferred-idempotent mode");
    }

    [Theory]
    [InlineData("earliest", Confluent.Kafka.AutoOffsetReset.Earliest)]
    [InlineData("latest", Confluent.Kafka.AutoOffsetReset.Latest)]
    [InlineData("error", Confluent.Kafka.AutoOffsetReset.Error)]
    // "unknown" -> Latest was the silent fallback; a typo now throws (KafkaLoudConfigTests)
    public void BuildConsumerConfig_AutoOffsetReset_AllValues(string input, Confluent.Kafka.AutoOffsetReset expected)
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", GroupId = "g", AutoOffsetReset = input };
        var config = opts.BuildConsumerConfig();
        config.AutoOffsetReset.Should().Be(expected);
    }

    [Theory]
    [InlineData("none", Confluent.Kafka.Acks.None)]
    [InlineData("0", Confluent.Kafka.Acks.None)]
    [InlineData("leader", Confluent.Kafka.Acks.Leader)]
    [InlineData("1", Confluent.Kafka.Acks.Leader)]
    [InlineData("all", Confluent.Kafka.Acks.All)]
    [InlineData("-1", Confluent.Kafka.Acks.All)]
    // "unknown" -> Leader was the silent fallback; a typo now throws (KafkaLoudConfigTests)
    public void BuildProducerConfig_Acks_AllValues(string input, Confluent.Kafka.Acks expected)
    {
        var opts = new KafkaEndpointOptions { Brokers = "x:9092", Acks = input };
        var config = opts.BuildProducerConfig();
        config.Acks.Should().Be(expected);
    }

    [Fact]
    public void BuildConsumerConfig_WithSaslSecurity_AppliesCredentials()
    {
        var opts = new KafkaEndpointOptions
        {
            Brokers = "kafka:9093",
            SecurityProtocol = "SaslPlaintext",
            SaslMechanism = "Plain",
            SaslUsername = "user",
            SaslPassword = "pass",
            GroupId = "g"
        };

        var config = opts.BuildConsumerConfig();

        config.SecurityProtocol.Should().Be(Confluent.Kafka.SecurityProtocol.SaslPlaintext);
        config.SaslMechanism.Should().Be(Confluent.Kafka.SaslMechanism.Plain);
        config.SaslUsername.Should().Be("user");
        config.SaslPassword.Should().Be("pass");
    }
}
