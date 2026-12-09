using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using redb.Route.Tests.Conformance;

namespace redb.Route.Tests.Kafka;

/// <summary>
/// The Kafka stand of the fault runs: one KRaft node (controller and broker) at localhost:39092 with host networking,
/// started by <c>tests/docker/run-fault-suite.sh --broker kafka</c>, reached through Confluent.Kafka directly, not
/// through the connector. Its data stays in the container, so topics and committed offsets outlive a stop and a start.
/// The three-node cluster of the compose file does not fit: stopping one node of three tests a leader change, not a
/// lost connection. Its container, when <see cref="ContainerVariable"/> names it, is broken with <see cref="BrokerFault"/>;
/// the broker is ready when it answers an API versions request.
/// </summary>
public sealed class KafkaFaultStand : IConnectorStand
{
    /// <summary>The variable that names the Kafka container a test may stop and restart.</summary>
    public const string ContainerVariable = "REDB_TEST_KAFKA_CONTAINER";

    /// <summary>The bootstrap server of the stand.</summary>
    public const string Brokers = "localhost:39092";

    /// <summary>The stand of this process.</summary>
    public static KafkaFaultStand Instance { get; } = new();

    private KafkaFaultStand()
    {
    }

    /// <inheritdoc />
    public BrokerFault? Fault { get; } = BrokerFault.FromEnvironment(ContainerVariable,
        "/opt/kafka/bin/kafka-broker-api-versions.sh", "--bootstrap-server", Brokers);

    /// <inheritdoc />
    public TimeSpan Wait { get; } = BrokerFault.DefaultWait;

    /// <summary>Creates a topic with one partition and waits until it has a leader.</summary>
    public static async Task<string> CreateTopicAsync(string prefix)
    {
        var topic = $"{prefix}-{Guid.NewGuid():N}";
        using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = Brokers }).Build();
        await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, NumPartitions = 1, ReplicationFactor = 1 }]);
        var deadline = DateTime.UtcNow + BrokerFault.DefaultWait;
        while (true)
        {
            var metadata = admin.GetMetadata(topic, TimeSpan.FromSeconds(10)).Topics.SingleOrDefault(t => t.Topic == topic);
            if (metadata is { Error.IsError: false } && metadata.Partitions.Count == 1 && metadata.Partitions[0].Leader >= 0)
                return topic;
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"topic {topic} has no leader after {BrokerFault.DefaultWait}.");
            await Task.Delay(200);
        }
    }

    /// <inheritdoc />
    public async Task PutAsync(string destination, string body, CancellationToken ct = default)
    {
        using var producer = new ProducerBuilder<Null, string>(new ProducerConfig
        {
            BootstrapServers = Brokers, MessageTimeoutMs = 60000,
        }).Build();
        await producer.ProduceAsync(destination, new Message<Null, string> { Value = body }, ct);
    }

    /// <summary>
    /// The consumer group a route on <paramref name="topic"/> reads with in the conformance cases: Kafka keeps the records,
    /// so "taken off the queue" is "committed by this group", and <see cref="DrainAsync"/> reads as this group too.
    /// </summary>
    public static string GroupOf(string topic) => $"conformance-{topic}";

    /// <inheritdoc />
    /// <remarks>
    /// Reads as the group of <see cref="GroupOf"/> from its committed offsets (the start of the topic when it has none),
    /// committed transactions only, and commits what it read.
    /// </remarks>
    public Task<IReadOnlyList<string>> DrainAsync(string destination, TimeSpan wait, CancellationToken ct = default)
        => Task.Run<IReadOnlyList<string>>(() =>
        {
            using var consumer = new ConsumerBuilder<Ignore, byte[]>(new ConsumerConfig
            {
                BootstrapServers = Brokers, GroupId = GroupOf(destination),
                AutoOffsetReset = AutoOffsetReset.Earliest, IsolationLevel = IsolationLevel.ReadCommitted,
                EnableAutoCommit = false,
            }).Build();
            consumer.Subscribe(destination);
            var bodies = new List<string>();
            var deadline = DateTime.UtcNow + wait;
            while (DateTime.UtcNow < deadline && !ct.IsCancellationRequested)
            {
                var result = consumer.Consume(TimeSpan.FromMilliseconds(200));
                if (result?.Message is null)
                {
                    if (bodies.Count > 0) break;
                    continue;
                }
                bodies.Add(result.Message.Value is null ? "" : Encoding.UTF8.GetString(result.Message.Value));
                consumer.Commit(result);
            }
            consumer.Close();
            return bodies;
        }, ct);
}
